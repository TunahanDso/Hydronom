using System.Diagnostics;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Execution;
using Hydronom.Runtime.StateRuntime;

namespace Hydronom.Runtime.Control;

/// <summary>Coherent command server snapshot. Epoch changes invalidate cached automatic outputs.</summary>
public readonly record struct ControlAuthoritySnapshot(
    long Epoch, bool Armed, bool EmergencyStop, bool ManualMode,
    long HeartbeatTick, long ManualTick, CommandServer.ManualDriveState ManualDrive);

public readonly record struct AutomaticControlCandidate(
    DecisionCommand Command, long Epoch, long IntentTick, long OutputTick, long TaskRevision = 0, long WorldRevision = 0);

public readonly record struct SimulationActuationResult(
    string Mode, string Reason, DecisionCommand Desired, SafetyLimitReport LimitReport,
    VehicleState WrenchState, ActuatorAllocationReport AllocationReport);

/// <summary>
/// Final host-model gate. The runtime invokes it under the command authority lock,
/// even when the actuator cadence is not due. Never grants physical I/O authority.
/// </summary>
public sealed class SimulationActuationGate
{
    public const double MaxControlAgeMs = 500;
    private readonly SafetyLimiter _limiter;
    private readonly ActuatorManager _manager;
    private readonly HydRustHostProcessExecutor? _externalHydRustExecutor;
    private readonly int _heartbeatTimeoutMs;
    private readonly int _manualTimeoutMs;
    private long? _appliedEpoch;
    private long? _appliedTaskRevision;
    private long? _appliedWorldRevision;
    private SafetyLimitReport _lastLimit;
    private DecisionCommand _lastDesired = DecisionCommand.Zero;
    private long _csharpAllocatorCallCount;
    private long _externalHydRustCommandCount;
    private long _externalHydRustFailedCount;
    private long _physicalOutputCount;
    private ulong _nextExternalCommandId;
    private bool[]? _reportedHealth;
    private double[]? _reportedShares;
    private HydRustHostExecutionResult? _lastExternalResult;
    private VehicleState _lastExternalWrenchState = VehicleState.Zero;
    private ActuatorAllocationReport _lastExternalAllocationReport = ActuatorAllocationReport.Empty;

    public SimulationActuationGate(SafetyLimiter limiter, ActuatorManager manager,
        int heartbeatTimeoutMs, int manualTimeoutMs,
        HydRustHostProcessExecutor? externalHydRustExecutor = null)
    {
        _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _externalHydRustExecutor = externalHydRustExecutor;
        if (heartbeatTimeoutMs <= 0 || manualTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(heartbeatTimeoutMs), "Control timeouts must be positive.");
        _heartbeatTimeoutMs = heartbeatTimeoutMs;
        _manualTimeoutMs = manualTimeoutMs;
        _lastLimit = SafetyLimitReport.Empty;
    }

    /// <summary>The host allocates, so it must know which virtual drives do not work. It starts with all of them working.</summary>
    private void ReportHealthChange(HydRustHostProcessExecutor host)
    {
        var thrusters = _manager.Thrusters;
        if (thrusters.Count is 0 or > 8)
            return;
        bool changed = false;
        for (int i = 0; i < thrusters.Count && !changed; i++)
            changed = thrusters[i].IsHealthy != (_reportedHealth is not { } old || i >= old.Length || old[i]);
        double[]? shares = _manager.ThrusterShares;
        if (!changed && (shares is null || (_reportedShares is not null && shares.AsSpan().SequenceEqual(_reportedShares))))
            return;
        _reportedHealth = [.. thrusters.Select(t => t.IsHealthy)];
        _reportedShares = shares;
        host.ReportActuatorHealth(_reportedHealth, shares);
    }

    public long CSharpAllocatorCallCount => Interlocked.Read(ref _csharpAllocatorCallCount);
    /// <summary>Commands that were handed to hydrust-host, whatever became of them.</summary>
    public long ExternalHydRustCommandCount => Interlocked.Read(ref _externalHydRustCommandCount);
    /// <summary>The part of them that the host did not carry out, or answered with a latched fault. The output was neutral then.</summary>
    public long ExternalHydRustFailedCount => Interlocked.Read(ref _externalHydRustFailedCount);
    public long PhysicalOutputCount => Interlocked.Read(ref _physicalOutputCount);
    public HydRustHostExecutionResult? LastExternalHydRustResult => _lastExternalResult;
    public bool UsesExternalHydRustHost => _externalHydRustExecutor is not null;

    public static bool Fresh(long sampleTick, long nowTick, double maxAgeMs) =>
        sampleTick > 0 && nowTick >= sampleTick &&
        (nowTick - sampleTick) * 1000.0 / Stopwatch.Frequency <= maxAgeMs;

    public static bool Finite(DecisionCommand? cmd) =>
        cmd is not null && double.IsFinite(cmd.Fx) && double.IsFinite(cmd.Fy) &&
        double.IsFinite(cmd.Fz) && double.IsFinite(cmd.Tx) && double.IsFinite(cmd.Ty) && double.IsFinite(cmd.Tz);

    public SimulationActuationResult Tick(ControlAuthoritySnapshot authority,
        SimulationControlSnapshot state, AutomaticControlCandidate? automatic, DecisionCommand manual,
        long nowTick, DateTime nowUtc, double dt, bool applyDue, long? currentTaskRevision = null, long? currentWorldRevision = null)
    {
        if (authority.EmergencyStop) return Neutral("ESTOP", "ESTOP");
        if (!authority.Armed) return Neutral("DISARMED", "DISARMED");
        string mode = authority.ManualMode ? "MANUAL" : "AUTO";
        if (!double.IsFinite(dt) || dt <= 0 || dt > 0.25)
            return Neutral(mode, "INVALID_CONTROL_DT");
        if (!state.State.IsFinite || state.SampleUtc is not { } sample || sample.Kind != DateTimeKind.Utc ||
            nowUtc.Kind != DateTimeKind.Utc || sample > nowUtc ||
            (nowUtc - sample).TotalMilliseconds > MaxControlAgeMs)
            return Neutral(mode, "CONTROL_STATE_UNAVAILABLE");

        DecisionCommand desired;
        if (authority.ManualMode)
        {
            if (!Fresh(authority.HeartbeatTick, nowTick, _heartbeatTimeoutMs) ||
                !Fresh(authority.ManualTick, nowTick, _manualTimeoutMs))
                return Neutral("MANUAL-HOLD", "MANUAL_LEASE_EXPIRED");
            desired = manual;
        }
        else
        {
            if (automatic is not { } candidate || candidate.Epoch != authority.Epoch ||
                (currentTaskRevision is { } revision && candidate.TaskRevision != revision) ||
                (currentWorldRevision is { } worldRevision && candidate.WorldRevision != worldRevision) ||
                !Fresh(candidate.IntentTick, nowTick, MaxControlAgeMs) ||
                !Fresh(candidate.OutputTick, nowTick, MaxControlAgeMs))
                return Neutral(mode, "AUTO_OUTPUT_UNAVAILABLE");
            desired = candidate.Command;
        }

        if (!Finite(desired))
            return Neutral(mode, "INVALID_WRENCH");
        if (desired.IsZero)
            return Neutral(mode, "ZERO_WRENCH");

        long? taskRevision = authority.ManualMode ? null : currentTaskRevision;
        long? world = authority.ManualMode ? null : currentWorldRevision;
        bool transitioned = _appliedEpoch != authority.Epoch || _appliedTaskRevision != taskRevision ||
            _appliedWorldRevision != world;
        if (transitioned && !applyDue)
            return Neutral(mode, "AWAITING_AUTHORIZED_ACTUATOR_TICK");

        if (applyDue)
        {
            // Only a change of authority starts from zero. A new waypoint or a changed world gets its own authorized command,
            // and the limiter leads over from the last one: dropping the thrust in between would let a flying vehicle fall.
            if (_appliedEpoch != authority.Epoch)
            {
                _limiter.Reset();
                _limiter.LimitAdvanced(DecisionCommand.Zero, dt);
                if (_externalHydRustExecutor is null)
                    _manager.Neutralize("AUTHORITY_TRANSITION");
                else
                    ResetExternalCachedOutput("AUTHORITY_TRANSITION");
            }
            var limited = _limiter.LimitAdvanced(desired, dt);
            if (!Finite(limited.Output))
                return Neutral(mode, "INVALID_LIMITED_WRENCH");

            if (_externalHydRustExecutor is not null)
            {
                // HYD-H08 / HYD-S03: External HydRust Host owns allocation exclusively.
                // C# ActuatorManager.Apply is NEVER called, and failure/crash NEVER falls back to C#.
                ReportHealthChange(_externalHydRustExecutor);
                ulong cmdId = ++_nextExternalCommandId;
                var rustRes = _externalHydRustExecutor.ExecuteBodyWrenchOrFailClosed(
                    commandId: cmdId,
                    desiredForceBody: new Vec3(limited.Output.Fx, limited.Output.Fy, limited.Output.Fz),
                    desiredTorqueBody: new Vec3(limited.Output.Tx, limited.Output.Ty, limited.Output.Tz),
                    leaseMs: 500);
                Interlocked.Increment(ref _externalHydRustCommandCount);
                if (rustRes.OutputDomainCode != 1) // 1 == ExecutionOutputDomain::VirtualSimulation
                    Interlocked.Increment(ref _physicalOutputCount);
                _lastExternalResult = rustRes;

                if (!rustRes.Succeeded || rustRes.FaultLatched)
                {
                    Interlocked.Increment(ref _externalHydRustFailedCount);
                    return Neutral(mode, rustRes.DiagnosticReason);
                }

                _lastLimit = limited;
                _lastDesired = desired;
                _appliedEpoch = authority.Epoch;
                _appliedTaskRevision = taskRevision;
                _appliedWorldRevision = world;

                _lastExternalWrenchState = VehicleState.Zero with
                {
                    LinearForce = rustRes.AchievedForceBody,
                    AngularTorque = rustRes.AchievedTorqueBody
                };
                _lastExternalAllocationReport = BuildExternalAllocationReport(limited.Output, rustRes);
                return new(
                    mode,
                    rustRes.Neutralized ? "HYDRUST_HOST_NEUTRALIZED" : "HYDRUST_HOST_APPLIED",
                    _lastDesired,
                    _lastLimit,
                    _lastExternalWrenchState,
                    _lastExternalAllocationReport);
            }

            try
            {
                Interlocked.Increment(ref _csharpAllocatorCallCount);
                _manager.Apply(limited.Output);
                _lastLimit = limited;
                _lastDesired = desired;
                _appliedEpoch = authority.Epoch;
                _appliedTaskRevision = taskRevision;
                _appliedWorldRevision = world;
            }
            catch
            {
                Neutral(mode, "ACTUATOR_APPLY_FAILED");
                throw;
            }
        }

        if (_externalHydRustExecutor is not null)
        {
            if (!_externalHydRustExecutor.IsRunning || _externalHydRustExecutor.FaultLatched)
                return Neutral(mode, _externalHydRustExecutor.LastFaultReason);

            return new(
                mode,
                "HYDRUST_OUTPUT_HELD",
                _lastDesired,
                _lastLimit,
                _lastExternalWrenchState,
                _lastExternalAllocationReport);
        }

        var (actual, report) = _manager.ReadHostOutput();
        if (!actual.IsFinite)
            return Neutral(mode, "INVALID_ALLOCATED_WRENCH");
        if (report.Reason == "WATCHDOG")
            return Neutral(mode, "WATCHDOG");
        return new(mode, applyDue ? "ACTUATOR_COMMAND_APPLIED" : "ACTUATOR_OUTPUT_HELD",
            _lastDesired, _lastLimit, actual, report);
    }

    private void ResetExternalCachedOutput(string reason)
    {
        _lastExternalWrenchState = VehicleState.Zero;
        _lastExternalAllocationReport = ActuatorAllocationReport.Empty with { Reason = reason };
    }

    private ActuatorAllocationReport BuildExternalAllocationReport(
        DecisionCommand requested,
        HydRustHostExecutionResult rustRes)
    {
        var reqF = new Vec3(requested.Fx, requested.Fy, requested.Fz);
        var reqT = new Vec3(requested.Tx, requested.Ty, requested.Tz);
        var gotF = rustRes.AchievedForceBody;
        var gotT = rustRes.AchievedTorqueBody;
        double reqNorm = Math.Sqrt(reqF.X * reqF.X + reqF.Y * reqF.Y + reqF.Z * reqF.Z +
                                   reqT.X * reqT.X + reqT.Y * reqT.Y + reqT.Z * reqT.Z);
        double errNorm = Math.Sqrt(
            Math.Pow(reqF.X - gotF.X, 2) + Math.Pow(reqF.Y - gotF.Y, 2) + Math.Pow(reqF.Z - gotF.Z, 2) +
            Math.Pow(reqT.X - gotT.X, 2) + Math.Pow(reqT.Y - gotT.Y, 2) + Math.Pow(reqT.Z - gotT.Z, 2));
        double relErr = reqNorm > 1e-6 ? errNorm / reqNorm : 0.0;
        int revClamps = System.Numerics.BitOperations.PopCount(rustRes.ReverseClampedMask);
        int satCount = System.Numerics.BitOperations.PopCount(rustRes.SaturatedMask);
        double satRatio = rustRes.ChannelCount > 0 ? (double)satCount / rustRes.ChannelCount : 0.0;

        var forceErr = new Vec3(reqF.X - gotF.X, reqF.Y - gotF.Y, reqF.Z - gotF.Z);
        var torqueErr = new Vec3(reqT.X - gotT.X, reqT.Y - gotT.Y, reqT.Z - gotT.Z);
        bool hadSat = rustRes.SaturatedMask != 0;
        int healthy = Math.Min(rustRes.ChannelCount, _manager.Thrusters.Count(t => t.IsHealthy));
        bool limited = hadSat || rustRes.ReverseClampedMask != 0 || rustRes.Neutralized;

        return new ActuatorAllocationReport(
            Success: rustRes.Succeeded && !rustRes.FaultLatched,
            Reason: rustRes.DiagnosticReason,
            RequestedForceBody: reqF,
            RequestedTorqueBody: reqT,
            AchievedForceBody: gotF,
            AchievedTorqueBody: gotT,
            ForceErrorBody: forceErr,
            TorqueErrorBody: torqueErr,
            NormalizedError: relErr,
            SaturationRatio: satRatio,
            ActiveThrusterCount: rustRes.ChannelCount,
            HealthyThrusterCount: healthy,
            HadSaturation: hadSat,
            HadUnhealthyThruster: healthy < rustRes.ChannelCount,
            AuthorityLimited: limited,
            ReverseClampCount: revClamps);
    }

    private SimulationActuationResult Neutral(string mode, string reason)
    {
        _appliedEpoch = null;
        _appliedTaskRevision = null;
        _appliedWorldRevision = null;
        _lastDesired = DecisionCommand.Zero;
        _limiter.Reset();
        _lastLimit = SafetyLimitReport.Empty;

        if (_externalHydRustExecutor is not null)
        {
            ResetExternalCachedOutput(reason);
            return new(mode, reason, _lastDesired, _lastLimit, _lastExternalWrenchState, _lastExternalAllocationReport);
        }

        _manager.Neutralize(reason);
        var (actual, report) = _manager.ReadHostOutput();
        if (!actual.IsFinite || actual.LinearForce != Vec3.Zero || actual.AngularTorque != Vec3.Zero)
            throw new InvalidOperationException("Host-model neutralization failed.");
        return new(mode, reason, _lastDesired, _lastLimit, actual, report);
    }
}

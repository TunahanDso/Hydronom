using System.Diagnostics;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Actuators;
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
    private readonly int _heartbeatTimeoutMs;
    private readonly int _manualTimeoutMs;
    private long? _appliedEpoch;
    private long? _appliedTaskRevision;
    private long? _appliedWorldRevision;
    private SafetyLimitReport _lastLimit;
    private DecisionCommand _lastDesired = DecisionCommand.Zero;

    public SimulationActuationGate(SafetyLimiter limiter, ActuatorManager manager,
        int heartbeatTimeoutMs, int manualTimeoutMs)
    {
        _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        if (heartbeatTimeoutMs <= 0 || manualTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(heartbeatTimeoutMs), "Control timeouts must be positive.");
        _heartbeatTimeoutMs = heartbeatTimeoutMs;
        _manualTimeoutMs = manualTimeoutMs;
        _lastLimit = SafetyLimitReport.Empty;
    }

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
            if (transitioned)
            {
                _limiter.Reset();
                _limiter.LimitAdvanced(DecisionCommand.Zero, dt);
                _manager.Neutralize("AUTHORITY_TRANSITION");
            }
            var limited = _limiter.LimitAdvanced(desired, dt);
            if (!Finite(limited.Output))
                return Neutral(mode, "INVALID_LIMITED_WRENCH");
            try
            {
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

        var (actual, report) = _manager.ReadHostOutput();
        if (!actual.IsFinite)
            return Neutral(mode, "INVALID_ALLOCATED_WRENCH");
        if (report.Reason == "WATCHDOG")
            return Neutral(mode, "WATCHDOG");
        return new(mode, applyDue ? "ACTUATOR_COMMAND_APPLIED" : "ACTUATOR_OUTPUT_HELD",
            _lastDesired, _lastLimit, actual, report);
    }

    private SimulationActuationResult Neutral(string mode, string reason)
    {
        _appliedEpoch = null;
        _appliedTaskRevision = null;
        _appliedWorldRevision = null;
        _lastDesired = DecisionCommand.Zero;
        _limiter.Reset();
        _lastLimit = SafetyLimitReport.Empty;
        _manager.Neutralize(reason);
        var (actual, report) = _manager.ReadHostOutput();
        if (!actual.IsFinite || actual.LinearForce != Vec3.Zero || actual.AngularTorque != Vec3.Zero)
            throw new InvalidOperationException("Host-model neutralization failed.");
        return new(mode, reason, _lastDesired, _lastLimit, actual, report);
    }
}

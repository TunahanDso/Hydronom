using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;

namespace Hydronom.Simulation.Actuators;

public enum ActuatorFaultKind
{
    Healthy = 0,
    TotalLoss = 1,
    DegradedEfficiency = 2,
    StuckAtCommand = 3
}

public readonly record struct ActuatorFaultState(
    ActuatorFaultKind Kind,
    double EfficiencyScale = 1.0,
    double StuckNormalizedCommand = 0.0)
{
    public static ActuatorFaultState Healthy => new(ActuatorFaultKind.Healthy, 1.0, 0.0);

    public static ActuatorFaultState TotalLoss() => new(ActuatorFaultKind.TotalLoss, 0.0, 0.0);

    public static ActuatorFaultState Degraded(double efficiencyScale)
    {
        if (!double.IsFinite(efficiencyScale) || efficiencyScale < 0.0 || efficiencyScale > 1.0)
            throw new ArgumentOutOfRangeException(nameof(efficiencyScale), efficiencyScale, "Efficiency scale must be in [0, 1].");
        return new(ActuatorFaultKind.DegradedEfficiency, efficiencyScale, 0.0);
    }

    public static ActuatorFaultState Stuck(double normalizedCommand)
    {
        if (!double.IsFinite(normalizedCommand) || normalizedCommand < -1.0 || normalizedCommand > 1.0)
            throw new ArgumentOutOfRangeException(nameof(normalizedCommand), normalizedCommand, "Stuck normalized command must be in [-1, 1].");
        return new(ActuatorFaultKind.StuckAtCommand, 1.0, normalizedCommand);
    }
}

public sealed record ScheduledActuatorFault(
    string ThrusterId,
    double StartTimeSec,
    double EndTimeSec,
    ActuatorFaultState Fault)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ThrusterId))
            throw new ArgumentException("ThrusterId is required.", nameof(ThrusterId));
        if (!double.IsFinite(StartTimeSec) || StartTimeSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(StartTimeSec));
        if (!double.IsFinite(EndTimeSec) || EndTimeSec < StartTimeSec)
            throw new ArgumentOutOfRangeException(nameof(EndTimeSec));
    }

    public bool IsActiveAt(double simulationTimeSec)
        => simulationTimeSec >= StartTimeSec && simulationTimeSec <= EndTimeSec;
}

public sealed record ThrusterDynamicChannelSnapshot(
    string LogicalId,
    double CommandedNormalized,
    double EffectiveNormalized,
    double ActualThrustN,
    double ElectricalPowerW,
    ActuatorFaultKind ActiveFault);

public sealed record ActuatorDynamicsStepResult(
    Wrench6Dof NetWrench,
    Vec3 NetForceBodyN,
    Vec3 NetTorqueBodyNm,
    double TotalElectricalPowerW,
    double VoltageScaleFactor,
    IReadOnlyList<ThrusterDynamicChannelSnapshot> Channels);

/// <summary>
/// Deterministic actuator and ESC dynamics model:
/// - 1st-order exponential ESC/propeller lag with configurable time constant τ [s]
/// - Asymmetric forward/reverse thrust saturation and non-reversible clamping
/// - Voltage-sag thrust derating when coupled with <see cref="BatteryEnergyModel"/>
/// - Explicit per-thruster manual and time-scheduled faults (loss, degradation, stuck)
/// </summary>
public sealed class ActuatorDynamicsModel
{
    private sealed class ChannelState
    {
        public ChannelState(DigitalTwinThrusterSpec spec)
        {
            Spec = spec;
            DirectionUnit = spec.Direction.Normalize();
            if (DirectionUnit.Length < 1e-6)
                throw new ArgumentException($"Thruster '{spec.LogicalId}' has zero direction vector.");
        }

        public DigitalTwinThrusterSpec Spec { get; }
        public Vec3 DirectionUnit { get; }
        public double EffectiveNormalized { get; set; }
        public ActuatorFaultState ManualFault { get; set; } = ActuatorFaultState.Healthy;
    }

    private readonly ChannelState[] _channels;
    private readonly Dictionary<string, ChannelState> _byId;
    private readonly List<ScheduledActuatorFault> _scheduledFaults = new();
    private readonly Vec3 _centerOfMassBodyM;

    public ActuatorDynamicsModel(
        IEnumerable<DigitalTwinThrusterSpec> thrusters,
        Vec3 centerOfMassBodyM = default,
        double timeConstantSec = 0.08,
        double deadbandNormalized = 0.0,
        double idlePowerPerThrusterW = 1.5,
        double powerPerNewtonThreeHalves = 0.65,
        double escEfficiency = 0.85)
    {
        ArgumentNullException.ThrowIfNull(thrusters);

        if (!double.IsFinite(timeConstantSec) || timeConstantSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(timeConstantSec), timeConstantSec, "Actuator time constant must be finite and >= 0 [s].");
        if (!double.IsFinite(deadbandNormalized) || deadbandNormalized < 0.0 || deadbandNormalized >= 1.0)
            throw new ArgumentOutOfRangeException(nameof(deadbandNormalized), deadbandNormalized, "Deadband must be in [0, 1).");
        if (!double.IsFinite(idlePowerPerThrusterW) || idlePowerPerThrusterW < 0.0)
            throw new ArgumentOutOfRangeException(nameof(idlePowerPerThrusterW));
        if (!double.IsFinite(powerPerNewtonThreeHalves) || powerPerNewtonThreeHalves < 0.0)
            throw new ArgumentOutOfRangeException(nameof(powerPerNewtonThreeHalves));
        if (!double.IsFinite(escEfficiency) || escEfficiency <= 0.0 || escEfficiency > 1.0)
            throw new ArgumentOutOfRangeException(nameof(escEfficiency));

        _centerOfMassBodyM = centerOfMassBodyM;
        TimeConstantSec = timeConstantSec;
        DeadbandNormalized = deadbandNormalized;
        IdlePowerPerThrusterW = idlePowerPerThrusterW;
        PowerPerNewtonThreeHalves = powerPerNewtonThreeHalves;
        EscEfficiency = escEfficiency;

        _channels = thrusters.Select(t => new ChannelState(t)).ToArray();
        _byId = new Dictionary<string, ChannelState>(StringComparer.OrdinalIgnoreCase);
        foreach (var ch in _channels)
        {
            if (!_byId.TryAdd(ch.Spec.LogicalId, ch))
                throw new ArgumentException($"Duplicate thruster LogicalId '{ch.Spec.LogicalId}'.");
        }
    }

    public static ActuatorDynamicsModel FromDigitalTwin(
        VehicleDigitalTwinView digitalTwin,
        double timeConstantSec = 0.08,
        double deadbandNormalized = 0.0)
    {
        ArgumentNullException.ThrowIfNull(digitalTwin);
        return new ActuatorDynamicsModel(
            digitalTwin.LogicalThrusters,
            digitalTwin.CenterOfMassM,
            timeConstantSec: timeConstantSec,
            deadbandNormalized: deadbandNormalized);
    }

    public double TimeConstantSec { get; }
    public double DeadbandNormalized { get; }
    public double IdlePowerPerThrusterW { get; }
    public double PowerPerNewtonThreeHalves { get; }
    public double EscEfficiency { get; }
    public int ChannelCount => _channels.Length;

    public void SetFault(string thrusterId, ActuatorFaultState fault)
    {
        if (!_byId.TryGetValue(thrusterId, out var ch))
            throw new KeyNotFoundException($"Unknown thruster '{thrusterId}'.");
        ch.ManualFault = fault;
    }

    public void AddScheduledFault(ScheduledActuatorFault scheduledFault)
    {
        ArgumentNullException.ThrowIfNull(scheduledFault);
        scheduledFault.Validate();
        if (!_byId.ContainsKey(scheduledFault.ThrusterId))
            throw new KeyNotFoundException($"Unknown thruster '{scheduledFault.ThrusterId}'.");
        _scheduledFaults.Add(scheduledFault);
    }

    public void Reset()
    {
        for (int i = 0; i < _channels.Length; i++)
        {
            _channels[i].EffectiveNormalized = 0.0;
            _channels[i].ManualFault = ActuatorFaultState.Healthy;
        }
    }

    public ActuatorDynamicsStepResult Step(
        IReadOnlyDictionary<string, double> normalizedCommands,
        Orientation vehicleOrientation,
        double dtSec,
        double simulationTimeSec,
        double voltageScaleFactor = 1.0)
    {
        ArgumentNullException.ThrowIfNull(normalizedCommands);
        if (!double.IsFinite(dtSec) || dtSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(dtSec), dtSec, "Time step must be finite and strictly positive.");
        if (!double.IsFinite(simulationTimeSec))
            throw new ArgumentOutOfRangeException(nameof(simulationTimeSec));
        if (!double.IsFinite(voltageScaleFactor) || voltageScaleFactor < 0.0 || voltageScaleFactor > 1.5)
            throw new ArgumentOutOfRangeException(nameof(voltageScaleFactor), voltageScaleFactor, "Voltage scale factor must be in [0, 1.5].");

        double alpha = TimeConstantSec <= 1e-9
            ? 1.0
            : 1.0 - Math.Exp(-dtSec / TimeConstantSec);

        var totalForceBody = Vec3.Zero;
        var totalTorqueBody = Vec3.Zero;
        double totalPowerW = 0.0;
        var snapshots = new ThrusterDynamicChannelSnapshot[_channels.Length];

        for (int i = 0; i < _channels.Length; i++)
        {
            var ch = _channels[i];
            double rawCmd = normalizedCommands.TryGetValue(ch.Spec.LogicalId, out var val) ? val : 0.0;
            if (!double.IsFinite(rawCmd))
                throw new ArgumentException($"Non-finite actuator command for thruster '{ch.Spec.LogicalId}'.", nameof(normalizedCommands));

            double clampedCmd = Math.Clamp(rawCmd, ch.Spec.CanReverse ? -1.0 : 0.0, 1.0);
            if (Math.Abs(clampedCmd) < DeadbandNormalized)
                clampedCmd = 0.0;

            var activeFault = ResolveActiveFault(ch, simulationTimeSec);

            double targetNormalized = activeFault.Kind switch
            {
                ActuatorFaultKind.TotalLoss => 0.0,
                ActuatorFaultKind.StuckAtCommand => Math.Clamp(activeFault.StuckNormalizedCommand, ch.Spec.CanReverse ? -1.0 : 0.0, 1.0),
                _ => clampedCmd
            };

            if (activeFault.Kind == ActuatorFaultKind.TotalLoss)
            {
                ch.EffectiveNormalized = 0.0;
            }
            else
            {
                ch.EffectiveNormalized += (targetNormalized - ch.EffectiveNormalized) * alpha;
            }

            double effScale = activeFault.Kind == ActuatorFaultKind.DegradedEfficiency
                ? activeFault.EfficiencyScale
                : (activeFault.Kind == ActuatorFaultKind.TotalLoss ? 0.0 : 1.0);

            double nominalThrustN = ch.EffectiveNormalized >= 0.0
                ? ch.EffectiveNormalized * ch.Spec.MaxForwardThrustN
                : ch.EffectiveNormalized * ch.Spec.MaxReverseThrustN;

            double actualThrustN = nominalThrustN * effScale * voltageScaleFactor;

            var forceBody = ch.DirectionUnit * actualThrustN;
            var leverArm = ch.Spec.PositionM - _centerOfMassBodyM;
            var torqueBody = Vec3.Cross(leverArm, forceBody);

            totalForceBody += forceBody;
            totalTorqueBody += torqueBody;

            double powerW = activeFault.Kind == ActuatorFaultKind.TotalLoss
                ? 0.0
                : IdlePowerPerThrusterW + (PowerPerNewtonThreeHalves * Math.Pow(Math.Abs(actualThrustN), 1.5) / EscEfficiency);

            totalPowerW += powerW;

            snapshots[i] = new ThrusterDynamicChannelSnapshot(
                LogicalId: ch.Spec.LogicalId,
                CommandedNormalized: clampedCmd,
                EffectiveNormalized: ch.EffectiveNormalized,
                ActualThrustN: actualThrustN,
                ElectricalPowerW: powerW,
                ActiveFault: activeFault.Kind);
        }

        var netWrench = Wrench6Dof.FromBodyWrench(totalForceBody, totalTorqueBody, vehicleOrientation);
        return new ActuatorDynamicsStepResult(
            NetWrench: netWrench,
            NetForceBodyN: totalForceBody,
            NetTorqueBodyNm: totalTorqueBody,
            TotalElectricalPowerW: totalPowerW,
            VoltageScaleFactor: voltageScaleFactor,
            Channels: snapshots);
    }

    private ActuatorFaultState ResolveActiveFault(ChannelState ch, double simulationTimeSec)
    {
        for (int i = _scheduledFaults.Count - 1; i >= 0; i--)
        {
            var rule = _scheduledFaults[i];
            if (string.Equals(rule.ThrusterId, ch.Spec.LogicalId, StringComparison.OrdinalIgnoreCase) &&
                rule.IsActiveAt(simulationTimeSec))
            {
                return rule.Fault;
            }
        }

        return ch.ManualFault;
    }
}

using System;
using System.Collections.Generic;

namespace Hydronom.Simulation.Actuators;

/// <summary>
/// Epistemic provenance status for each energy accounting channel (mirrors <c>TelemetryValueKindV1</c>
/// without introducing a <c>Hydronom.Simulation</c> -> <c>Hydronom.Contracts</c> dependency).
/// </summary>
public enum EnergyChannelKind
{
    Measured = 0,
    Computed = 1,
    Estimated = 2,
    Unavailable = 3,
    NotApplicable = 4
}

/// <summary>
/// Audited energy quantity with unit, source, uncertainty, and epistemic classification.
/// </summary>
public sealed record AuditedEnergyChannel(
    string Name,
    double? Value,
    string Unit,
    EnergyChannelKind Kind,
    string Source,
    double? RelativeUncertainty = null);

/// <summary>
/// Configuration of explicitly modeled energy sinks/sources.
/// Omitting a parameter (null) marks that channel explicitly <see cref="EnergyChannelKind.Unavailable"/>
/// rather than inventing unsubstantiated electrical losses.
/// </summary>
public sealed record EnergyAccountingSpec(
    double? ActuatorEfficiency = null,
    double? AuxiliaryLoadPowerW = null,
    double? ComputingLoadPowerW = null,
    bool SupportsRegenerativeBraking = false,
    double? RegenerativeEfficiency = null,
    BatteryEnergyModel? BatteryModel = null);

public sealed record EnergyStepInput(
    double DeltaTimeSec,
    double MechanicalWorkJ,
    double DragDissipationJ,
    double RollingLossJ,
    bool RollingLossApplicable = false,
    double? DirectPropulsionElectricalPowerW = null,
    double BrakingMechanicalEnergyJ = 0.0,
    bool IsLearningExperimentActive = false);

public sealed record EnergyAccountingSnapshot(
    double CumulativeMechanicalWorkJ,
    double CumulativeDragDissipationJ,
    double CumulativeRollingLossJ,
    double? CumulativePropulsionElectricalWh,
    double? CumulativeAuxiliaryWh,
    double? CumulativeComputingWh,
    double? CumulativeLearningWh,
    double? CumulativeRegenerativeWh,
    double? CumulativeNetElectricalWh,
    double? BatteryStateOfCharge,
    double? BatteryRemainingWh,
    IReadOnlyList<AuditedEnergyChannel> Channels);

/// <summary>
/// SI-exact physical energy accounting engine (P05-P1.3).
/// Tracks mechanical work, drag and rolling dissipation, actuator-efficiency electrical draw,
/// auxiliary/compute loads, learning experiment energy, optional regenerative braking, and optional battery SoC.
/// Never invents electrical parameters that are not present in <see cref="EnergyAccountingSpec"/>.
/// </summary>
public sealed class PhysicalEnergyAccountingModel
{
    public const double JoulesPerWattHour = 3600.0;

    private readonly EnergyAccountingSpec _spec;
    private double _mechWorkJ;
    private double _dragLossJ;
    private double _rollingLossJ;
    private bool _rollingApplicableSeen;
    private double _propElecJ;
    private bool _propElecModeled;
    private double _auxJ;
    private double _computeJ;
    private double _learningElecJ;
    private double _regenElecJ;

    public PhysicalEnergyAccountingModel(EnergyAccountingSpec? spec = null)
    {
        _spec = spec ?? new EnergyAccountingSpec();

        if (_spec.ActuatorEfficiency is { } eta && (!double.IsFinite(eta) || eta <= 0.0 || eta > 1.0))
            throw new ArgumentOutOfRangeException(nameof(spec), "ActuatorEfficiency must be in (0, 1].");
        if (_spec.AuxiliaryLoadPowerW is { } aux && (!double.IsFinite(aux) || aux < 0.0))
            throw new ArgumentOutOfRangeException(nameof(spec), "AuxiliaryLoadPowerW must be finite and >= 0.");
        if (_spec.ComputingLoadPowerW is { } comp && (!double.IsFinite(comp) || comp < 0.0))
            throw new ArgumentOutOfRangeException(nameof(spec), "ComputingLoadPowerW must be finite and >= 0.");
        if (_spec.RegenerativeEfficiency is { } regen && (!double.IsFinite(regen) || regen < 0.0 || regen > 1.0))
            throw new ArgumentOutOfRangeException(nameof(spec), "RegenerativeEfficiency must be in [0, 1].");
    }

    public static double JoulesToWh(double joules) => joules / JoulesPerWattHour;
    public static double WhToJoules(double wattHours) => wattHours * JoulesPerWattHour;
    public static double PowerSecondsToJoules(double watts, double dtSec) => watts * dtSec;

    public EnergyAccountingSnapshot Step(EnergyStepInput input)
    {
        if (!double.IsFinite(input.DeltaTimeSec) || input.DeltaTimeSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(input), "DeltaTimeSec must be finite and > 0.");
        if (!double.IsFinite(input.MechanicalWorkJ) || !double.IsFinite(input.DragDissipationJ) || !double.IsFinite(input.RollingLossJ))
            throw new ArgumentOutOfRangeException(nameof(input), "Energy inputs must be finite.");
        if (input.DragDissipationJ < -1e-12 || input.RollingLossJ < -1e-12 || input.BrakingMechanicalEnergyJ < -1e-12)
            throw new ArgumentOutOfRangeException(nameof(input), "Dissipative/braking energies cannot be negative.");

        _mechWorkJ += input.MechanicalWorkJ;
        _dragLossJ += Math.Max(0.0, input.DragDissipationJ);
        if (input.RollingLossApplicable)
        {
            _rollingApplicableSeen = true;
            _rollingLossJ += Math.Max(0.0, input.RollingLossJ);
        }

        double stepPropElecJ = 0.0;
        bool stepPropAvailable = false;
        if (input.DirectPropulsionElectricalPowerW is { } directW && double.IsFinite(directW) && directW >= 0.0)
        {
            stepPropElecJ = directW * input.DeltaTimeSec;
            stepPropAvailable = true;
            _propElecModeled = true;
        }
        else if (_spec.ActuatorEfficiency is { } eta)
        {
            // Only positive propulsive mechanical work draws electrical energy; braking is handled separately.
            double positiveMechWorkJ = Math.Max(0.0, input.MechanicalWorkJ);
            stepPropElecJ = positiveMechWorkJ / eta;
            stepPropAvailable = true;
            _propElecModeled = true;
        }

        if (stepPropAvailable)
            _propElecJ += stepPropElecJ;

        double stepAuxJ = _spec.AuxiliaryLoadPowerW is { } auxW ? auxW * input.DeltaTimeSec : 0.0;
        double stepCompJ = _spec.ComputingLoadPowerW is { } compW ? compW * input.DeltaTimeSec : 0.0;
        _auxJ += stepAuxJ;
        _computeJ += stepCompJ;

        double stepRegenJ = 0.0;
        if (_spec.SupportsRegenerativeBraking && _spec.RegenerativeEfficiency is { } regenEta && input.BrakingMechanicalEnergyJ > 0.0)
        {
            stepRegenJ = input.BrakingMechanicalEnergyJ * regenEta;
            _regenElecJ += stepRegenJ;
        }

        double stepNetElecJ = Math.Max(0.0, stepPropElecJ + stepAuxJ + stepCompJ - stepRegenJ);
        if (input.IsLearningExperimentActive && stepPropAvailable)
        {
            _learningElecJ += stepNetElecJ;
        }

        BatteryEnergySnapshot? batSnap = null;
        if (_spec.BatteryModel is not null && stepPropAvailable)
        {
            double netPropPowerW = Math.Max(0.0, (stepPropElecJ - stepRegenJ) / input.DeltaTimeSec);
            batSnap = _spec.BatteryModel.Step(netPropPowerW, input.DeltaTimeSec);
        }

        return BuildSnapshot(batSnap);
    }

    private EnergyAccountingSnapshot BuildSnapshot(BatteryEnergySnapshot? batSnap)
    {
        double? propWh = _propElecModeled ? JoulesToWh(_propElecJ) : null;
        double? auxWh = _spec.AuxiliaryLoadPowerW.HasValue ? JoulesToWh(_auxJ) : null;
        double? compWh = _spec.ComputingLoadPowerW.HasValue ? JoulesToWh(_computeJ) : null;
        double? learningWh = _propElecModeled ? JoulesToWh(_learningElecJ) : null;
        double? regenWh = _spec.SupportsRegenerativeBraking && _spec.RegenerativeEfficiency.HasValue
            ? JoulesToWh(_regenElecJ)
            : null;

        double? netElecWh = _propElecModeled
            ? Math.Max(0.0, (propWh ?? 0.0) + (auxWh ?? 0.0) + (compWh ?? 0.0) - (regenWh ?? 0.0))
            : null;

        var channels = new List<AuditedEnergyChannel>
        {
            new("mechanical_work", _mechWorkJ, "J", EnergyChannelKind.Computed, "integrator_work_integral", 0.01),
            new("drag_dissipation", _dragLossJ, "J", EnergyChannelKind.Computed, "hydro_aero_dissipation_integral", 0.02),
            new("rolling_resistance_loss", _rollingApplicableSeen ? _rollingLossJ : null, "J",
                _rollingApplicableSeen ? EnergyChannelKind.Computed : EnergyChannelKind.NotApplicable,
                _rollingApplicableSeen ? "ground_rolling_resistance" : "non_ground_medium", _rollingApplicableSeen ? 0.05 : null),
            new("propulsion_electrical_energy", propWh, "Wh",
                propWh.HasValue ? EnergyChannelKind.Estimated : EnergyChannelKind.Unavailable,
                propWh.HasValue ? "actuator_efficiency_or_direct_power" : "unmodeled_actuator_efficiency", propWh.HasValue ? 0.15 : null),
            new("auxiliary_load_energy", auxWh, "Wh",
                auxWh.HasValue ? EnergyChannelKind.Estimated : EnergyChannelKind.Unavailable,
                auxWh.HasValue ? "configured_auxiliary_load" : "unconfigured_auxiliary_load", auxWh.HasValue ? 0.10 : null),
            new("computing_load_energy", compWh, "Wh",
                compWh.HasValue ? EnergyChannelKind.Estimated : EnergyChannelKind.Unavailable,
                compWh.HasValue ? "configured_compute_load" : "unconfigured_compute_load", compWh.HasValue ? 0.10 : null),
            new("learning_experiment_energy", learningWh, "Wh",
                learningWh.HasValue ? EnergyChannelKind.Estimated : EnergyChannelKind.Unavailable,
                learningWh.HasValue ? "active_learning_window_accounting" : "propulsion_electrical_unavailable", learningWh.HasValue ? 0.15 : null),
            new("regenerative_energy", regenWh, "Wh",
                regenWh.HasValue ? EnergyChannelKind.Estimated : EnergyChannelKind.NotApplicable,
                regenWh.HasValue ? "regenerative_braking_model" : "regeneration_not_supported", regenWh.HasValue ? 0.20 : null),
            new("battery_state_of_charge", batSnap?.StateOfCharge, "ratio[0..1]",
                batSnap is not null ? EnergyChannelKind.Estimated : EnergyChannelKind.Unavailable,
                batSnap is not null ? "coulomb_counting_ocv_rint" : "no_battery_model_configured", batSnap is not null ? 0.05 : null)
        };

        return new EnergyAccountingSnapshot(
            CumulativeMechanicalWorkJ: _mechWorkJ,
            CumulativeDragDissipationJ: _dragLossJ,
            CumulativeRollingLossJ: _rollingLossJ,
            CumulativePropulsionElectricalWh: propWh,
            CumulativeAuxiliaryWh: auxWh,
            CumulativeComputingWh: compWh,
            CumulativeLearningWh: learningWh,
            CumulativeRegenerativeWh: regenWh,
            CumulativeNetElectricalWh: netElecWh,
            BatteryStateOfCharge: batSnap?.StateOfCharge,
            BatteryRemainingWh: batSnap?.RemainingWh,
            Channels: channels);
    }
}

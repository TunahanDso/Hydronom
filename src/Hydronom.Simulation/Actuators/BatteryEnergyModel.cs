using System;

namespace Hydronom.Simulation.Actuators;

public sealed record BatteryEnergySnapshot(
    double StateOfCharge,
    double OpenCircuitVoltageV,
    double TerminalVoltageV,
    double DrawCurrentA,
    double TotalPowerW,
    double ConsumedWh,
    double RemainingWh,
    double VoltageScaleFactor,
    bool IsLowBattery,
    bool IsDepleted);

/// <summary>
/// Deterministic battery pack voltage-sag and Coulomb-counting energy model.
/// Models OCV(SoC), internal resistance voltage drop under electrical load,
/// hotel electronics load, and thrust-scaling voltage ratio.
/// </summary>
public sealed class BatteryEnergyModel
{
    private readonly double _initialSoc;
    private double _soc;
    private double _consumedWh;

    public BatteryEnergyModel(
        double nominalVoltageV = 22.2,
        double fullChargeVoltageV = 25.2,
        double emptyVoltageV = 19.2,
        double capacityAh = 16.0,
        double internalResistanceOhm = 0.04,
        double hotelLoadW = 25.0,
        double initialStateOfCharge = 1.0,
        double lowBatterySocThreshold = 0.20)
    {
        if (!double.IsFinite(nominalVoltageV) || nominalVoltageV <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(nominalVoltageV));
        if (!double.IsFinite(fullChargeVoltageV) || fullChargeVoltageV <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(fullChargeVoltageV));
        if (!double.IsFinite(emptyVoltageV) || emptyVoltageV <= 0.0 || emptyVoltageV >= fullChargeVoltageV)
            throw new ArgumentOutOfRangeException(nameof(emptyVoltageV), "EmptyVoltageV must be strictly positive and less than FullChargeVoltageV.");
        if (!double.IsFinite(capacityAh) || capacityAh <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(capacityAh));
        if (!double.IsFinite(internalResistanceOhm) || internalResistanceOhm < 0.0)
            throw new ArgumentOutOfRangeException(nameof(internalResistanceOhm));
        if (!double.IsFinite(hotelLoadW) || hotelLoadW < 0.0)
            throw new ArgumentOutOfRangeException(nameof(hotelLoadW));
        if (!double.IsFinite(initialStateOfCharge) || initialStateOfCharge < 0.0 || initialStateOfCharge > 1.0)
            throw new ArgumentOutOfRangeException(nameof(initialStateOfCharge));
        if (!double.IsFinite(lowBatterySocThreshold) || lowBatterySocThreshold < 0.0 || lowBatterySocThreshold > 1.0)
            throw new ArgumentOutOfRangeException(nameof(lowBatterySocThreshold));

        NominalVoltageV = nominalVoltageV;
        FullChargeVoltageV = fullChargeVoltageV;
        EmptyVoltageV = emptyVoltageV;
        CapacityAh = capacityAh;
        InternalResistanceOhm = internalResistanceOhm;
        HotelLoadW = hotelLoadW;
        LowBatterySocThreshold = lowBatterySocThreshold;
        _initialSoc = initialStateOfCharge;
        _soc = initialStateOfCharge;
        _consumedWh = 0.0;
    }

    public double NominalVoltageV { get; }
    public double FullChargeVoltageV { get; }
    public double EmptyVoltageV { get; }
    public double CapacityAh { get; }
    public double InternalResistanceOhm { get; }
    public double HotelLoadW { get; }
    public double LowBatterySocThreshold { get; }
    public double NominalCapacityWh => NominalVoltageV * CapacityAh;
    public double StateOfCharge => _soc;
    public double ConsumedWh => _consumedWh;

    public double ComputeOpenCircuitVoltage(double soc)
    {
        double s = Math.Clamp(soc, 0.0, 1.0);
        // Smooth nonlinear Li-ion OCV curve matching full/nominal/empty anchor points.
        double linear = EmptyVoltageV + (FullChargeVoltageV - EmptyVoltageV) * s;
        double knee = 0.12 * (FullChargeVoltageV - EmptyVoltageV) * (Math.Sqrt(s) - s);
        return Math.Clamp(linear + knee, EmptyVoltageV, FullChargeVoltageV);
    }

    public BatteryEnergySnapshot Step(double propulsionPowerW, double dtSec)
    {
        if (!double.IsFinite(propulsionPowerW) || propulsionPowerW < 0.0)
            throw new ArgumentOutOfRangeException(nameof(propulsionPowerW), propulsionPowerW, "Propulsion power must be finite and non-negative [W].");
        if (!double.IsFinite(dtSec) || dtSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(dtSec), dtSec, "Time step must be finite and strictly positive [s].");

        double ocv = ComputeOpenCircuitVoltage(_soc);
        if (_soc <= 1e-9)
        {
            return new BatteryEnergySnapshot(
                StateOfCharge: 0.0,
                OpenCircuitVoltageV: EmptyVoltageV,
                TerminalVoltageV: EmptyVoltageV,
                DrawCurrentA: 0.0,
                TotalPowerW: 0.0,
                ConsumedWh: _consumedWh,
                RemainingWh: 0.0,
                VoltageScaleFactor: 0.0,
                IsLowBattery: true,
                IsDepleted: true);
        }

        double totalPowerW = propulsionPowerW + HotelLoadW;

        // Solve P = V_term * I = (V_oc - I * R_int) * I => R_int * I^2 - V_oc * I + P = 0
        double currentA;
        if (InternalResistanceOhm <= 1e-12)
        {
            currentA = totalPowerW / ocv;
        }
        else
        {
            double disc = (ocv * ocv) - (4.0 * InternalResistanceOhm * totalPowerW);
            if (disc >= 0.0)
            {
                currentA = (ocv - Math.Sqrt(disc)) / (2.0 * InternalResistanceOhm);
            }
            else
            {
                // Maximum power transfer clamp (brownout condition)
                currentA = ocv / (2.0 * InternalResistanceOhm);
            }
        }

        double terminalVoltageV = Math.Max(0.5 * EmptyVoltageV, ocv - (currentA * InternalResistanceOhm));
        double actualPowerW = terminalVoltageV * currentA;

        double deltaAh = (currentA * dtSec) / 3600.0;
        double deltaSoc = deltaAh / CapacityAh;
        _soc = Math.Clamp(_soc - deltaSoc, 0.0, 1.0);
        _consumedWh += (actualPowerW * dtSec) / 3600.0;

        double remainingWh = Math.Max(0.0, _soc * NominalCapacityWh);
        double scaleFactor = _soc <= 1e-9
            ? 0.0
            : Math.Clamp(terminalVoltageV / NominalVoltageV, 0.0, 1.25);

        return new BatteryEnergySnapshot(
            StateOfCharge: _soc,
            OpenCircuitVoltageV: ocv,
            TerminalVoltageV: terminalVoltageV,
            DrawCurrentA: currentA,
            TotalPowerW: actualPowerW,
            ConsumedWh: _consumedWh,
            RemainingWh: remainingWh,
            VoltageScaleFactor: scaleFactor,
            IsLowBattery: _soc <= LowBatterySocThreshold,
            IsDepleted: _soc <= 1e-9);
    }

    public void Reset(double? stateOfCharge = null)
    {
        double resolved = stateOfCharge ?? _initialSoc;
        if (!double.IsFinite(resolved) || resolved < 0.0 || resolved > 1.0)
            throw new ArgumentOutOfRangeException(nameof(stateOfCharge));

        _soc = resolved;
        _consumedWh = 0.0;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Actuators;
using Hydronom.Simulation.Sensors;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class ActuatorBatteryAndFaultTests
{
    private static DigitalTwinThrusterSpec[] CreateDualThrusters() => new[]
    {
        new DigitalTwinThrusterSpec("left", "Port", new Vec3(-0.5, 0.3, 0.0), new Vec3(1.0, 0.0, 0.0), 40.0, 25.0, true),
        new DigitalTwinThrusterSpec("right", "Starboard", new Vec3(-0.5, -0.3, 0.0), new Vec3(1.0, 0.0, 0.0), 40.0, 25.0, true)
    };

    [Fact]
    public void ActuatorFirstOrderEscLag_MatchesExactAnalyticalExponentialStepResponse()
    {
        const double tau = 0.10; // 100 ms ESC time constant
        const double dt = 0.01;  // 10 ms step
        var model = new ActuatorDynamicsModel(CreateDualThrusters(), timeConstantSec: tau);
        var cmds = new Dictionary<string, double> { ["left"] = 1.0, ["right"] = 0.0 };

        ActuatorDynamicsStepResult? result = null;
        for (int i = 1; i <= 10; i++) // t = 0.10 s = 1 * tau
            result = model.Step(cmds, Orientation.Zero, dt, i * dt);

        // Exact analytical 1st-order response at t = tau: u(tau) = 1 - e^-1 ≈ 0.6321205588
        double expectedNormalized = 1.0 - Math.Exp(-1.0);
        double expectedThrustN = expectedNormalized * 40.0;
        var left = result!.Channels.Single(c => c.LogicalId == "left");

        Assert.True(Math.Abs(left.EffectiveNormalized - expectedNormalized) < 1e-9);
        Assert.True(Math.Abs(left.ActualThrustN - expectedThrustN) < 1e-8);
        // Port thruster at y=+0.3 pushing +X creates negative yaw torque: r × F = (-0.5, 0.3, 0) × (T, 0, 0) = (0, 0, -0.3*T)
        Assert.True(Math.Abs(result.NetTorqueBodyNm.Z - (-0.3 * expectedThrustN)) < 1e-8);
    }

    [Fact]
    public void ActuatorScheduledFaults_TotalLossDegradedAndStuck_ModifyWrenchAndPower()
    {
        var model = new ActuatorDynamicsModel(CreateDualThrusters(), timeConstantSec: 0.0);
        model.AddScheduledFault(new ScheduledActuatorFault("left", 1.0, 2.0, ActuatorFaultState.TotalLoss()));
        model.AddScheduledFault(new ScheduledActuatorFault("right", 2.5, 3.5, ActuatorFaultState.Degraded(0.5)));
        model.AddScheduledFault(new ScheduledActuatorFault("left", 4.0, 5.0, ActuatorFaultState.Stuck(-0.5)));

        var fullAhead = new Dictionary<string, double> { ["left"] = 1.0, ["right"] = 1.0 };

        // Nominal (t=0.5s): both at +40 N => 80 N total
        var nominal = model.Step(fullAhead, Orientation.Zero, 0.01, 0.5);
        Assert.Equal(80.0, nominal.NetForceBodyN.X, precision: 6);

        // Total loss on left (t=1.5s): left=0 N, right=40 N
        var loss = model.Step(fullAhead, Orientation.Zero, 0.01, 1.5);
        Assert.Equal(40.0, loss.NetForceBodyN.X, precision: 6);
        Assert.Equal(ActuatorFaultKind.TotalLoss, loss.Channels.Single(c => c.LogicalId == "left").ActiveFault);
        Assert.Equal(0.0, loss.Channels.Single(c => c.LogicalId == "left").ElectricalPowerW, precision: 9);

        // Degraded right at 50% (t=3.0s): left=40 N, right=20 N => 60 N
        var degraded = model.Step(fullAhead, Orientation.Zero, 0.01, 3.0);
        Assert.Equal(60.0, degraded.NetForceBodyN.X, precision: 6);
        Assert.Equal(ActuatorFaultKind.DegradedEfficiency, degraded.Channels.Single(c => c.LogicalId == "right").ActiveFault);

        // Stuck left at -0.5 (reverse max 25 N => -12.5 N) while commanding +1.0 (t=4.5s)
        var stuck = model.Step(fullAhead, Orientation.Zero, 0.01, 4.5);
        Assert.Equal(27.5, stuck.NetForceBodyN.X, precision: 6);
        Assert.Equal(ActuatorFaultKind.StuckAtCommand, stuck.Channels.Single(c => c.LogicalId == "left").ActiveFault);
    }

    [Fact]
    public void BatteryEnergyModel_IntegratesEnergyVoltageSagAndCouplesWithActuatorThrust()
    {
        var battery = new BatteryEnergyModel(
            nominalVoltageV: 22.2,
            fullChargeVoltageV: 25.2,
            emptyVoltageV: 19.2,
            capacityAh: 2.0, // small pack so discharge is observable in a short test
            internalResistanceOhm: 0.08,
            hotelLoadW: 20.0,
            initialStateOfCharge: 1.0,
            lowBatterySocThreshold: 0.25);

        var actuators = new ActuatorDynamicsModel(CreateDualThrusters(), timeConstantSec: 0.0);
        var cmds = new Dictionary<string, double> { ["left"] = 1.0, ["right"] = 1.0 };

        var firstAct = actuators.Step(cmds, Orientation.Zero, 1.0, 1.0, voltageScaleFactor: 1.0);
        var firstBat = battery.Step(firstAct.TotalElectricalPowerW, dtSec: 1.0);
        Assert.True(firstBat.TerminalVoltageV < firstBat.OpenCircuitVoltageV, "Loaded terminal voltage must sag below OCV.");
        Assert.True(firstBat.ConsumedWh > 0.0);

        // Discharge over time and confirm monotonic SoC drop, voltage drop, and reduced thrust under voltage sag
        BatteryEnergySnapshot lastBat = firstBat;
        ActuatorDynamicsStepResult lastAct = firstAct;
        for (int s = 2; s <= 400; s++)
        {
            lastAct = actuators.Step(cmds, Orientation.Zero, 1.0, s, voltageScaleFactor: lastBat.VoltageScaleFactor);
            lastBat = battery.Step(lastAct.TotalElectricalPowerW, dtSec: 1.0);
        }

        Assert.True(lastBat.StateOfCharge < firstBat.StateOfCharge);
        Assert.True(lastBat.TerminalVoltageV < firstBat.TerminalVoltageV);
        Assert.True(lastAct.NetForceBodyN.X < firstAct.NetForceBodyN.X, "Battery voltage sag must derate achievable thrust.");
    }

    [Fact]
    public void SeededSensorFaultInjector_Is100PercentReproducibleAndTriggersAllFaultModes()
    {
        var profile = new SensorDisturbanceProfile(
            SensorId: "gps_primary",
            IsGpsSensor: true,
            UnderwaterBlackoutDepthM: 0.2,
            ConstantBias: new Vec3(0.15, -0.05, 0.0),
            WhiteNoiseStdDev: new Vec3(0.05, 0.05, 0.02),
            RandomWalkStdDevPerSqrtSec: new Vec3(0.01, 0.01, 0.0),
            LatencySec: 0.02,
            DropoutProbability: 0.05,
            StuckProbability: 0.0,
            OutlierProbability: 0.05,
            OutlierMagnitude: new Vec3(12.0, -8.0, 0.0));

        var injectorA = new SensorFaultInjector(profile, seed: 424242UL);
        var injectorB = new SensorFaultInjector(profile, seed: 424242UL);

        var scheduledDropout = new ScheduledSensorFault("gps_primary", SensorFaultKind.Dropout, 1.0, 1.5);
        var scheduledStuck = new ScheduledSensorFault("gps_primary", SensorFaultKind.Stuck, 2.0, 2.5);
        var scheduledOutlier = new ScheduledSensorFault("gps_primary", SensorFaultKind.Outlier, 3.0, 3.2, new Vec3(50.0, 0.0, 0.0));

        foreach (var inj in new[] { injectorA, injectorB })
        {
            inj.AddScheduledFault(scheduledDropout);
            inj.AddScheduledFault(scheduledStuck);
            inj.AddScheduledFault(scheduledOutlier);
        }

        var t0 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var resultsA = new List<SensorFaultInjectionResult>();
        var resultsB = new List<SensorFaultInjectionResult>();

        for (int i = 0; i < 450; i++)
        {
            double simT = i * 0.01;
            // Submerge below water surface during t in [3.5, 4.0] to verify underwater GPS blackout
            double z = simT is >= 3.5 and <= 4.0 ? -1.5 : 0.0;
            var truth = new Vec3(simT * 2.0, Math.Sin(simT), z);
            var utc = t0.AddSeconds(simT);

            resultsA.Add(injectorA.Process(truth, utc, simT, 0.01, vehicleWorldZM: z, waterSurfaceZM: 0.0));
            resultsB.Add(injectorB.Process(truth, utc, simT, 0.01, vehicleWorldZM: z, waterSurfaceZM: 0.0));
        }

        // 100% bit-for-bit reproducibility with same seed
        Assert.Equal(resultsA.Count, resultsB.Count);
        for (int i = 0; i < resultsA.Count; i++)
        {
            Assert.Equal(resultsA[i], resultsB[i]);
        }

        // Confirm every fault class was actually triggered at expected times
        Assert.Contains(resultsA, r => !r.Delivered && r.AppliedFault == SensorFaultKind.Dropout);
        Assert.Contains(resultsA, r => r.Delivered && r.AppliedFault == SensorFaultKind.Stuck);
        Assert.Contains(resultsA, r => r.Delivered && r.AppliedFault == SensorFaultKind.Outlier && Math.Abs(r.MeasuredValue.X) > 40.0);
        Assert.Contains(resultsA, r => !r.Delivered && r.AppliedFault == SensorFaultKind.UnderwaterGpsBlackout);

        // Confirm latency delayed the very first two ticks (t=0.00, t=0.01) before releasing at t=0.02
        Assert.False(resultsA[0].Delivered);
        Assert.Equal(SensorFaultKind.Delayed, resultsA[0].AppliedFault);
    }

    [Fact]
    public void InvalidActuatorBatteryAndFaultConfigurations_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActuatorDynamicsModel(CreateDualThrusters(), timeConstantSec: -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ActuatorFaultState.Degraded(1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ActuatorFaultState.Stuck(2.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BatteryEnergyModel(emptyVoltageV: 30.0, fullChargeVoltageV: 25.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BatteryEnergyModel(capacityAh: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SensorDisturbanceProfile("imu", DropoutProbability: 1.2).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SensorDisturbanceProfile("imu", LatencySec: -0.05).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScheduledSensorFault("imu", SensorFaultKind.Dropout, 5.0, 2.0).Validate());
    }
}

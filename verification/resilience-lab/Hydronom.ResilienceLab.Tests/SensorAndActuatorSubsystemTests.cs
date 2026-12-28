using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// HYD-RL-03, HYD-RL-04, HYD-RL-06 — Direct verification of production Core &amp; Simulation fault models
/// (SensorFaultInjector, CDSE, StateAuthorityManager, MissionObservabilityGate, ActuatorDynamicsModel, BatteryEnergyModel).
/// Explicitly scoped as CoreSimulationSubsystem.
/// </summary>
public sealed class SensorAndActuatorSubsystemTests
{
    [Theory]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "temporary_loss")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "intermittent_loss")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "stale_measurement")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "position_bias")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "delayed_observation")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_gps", "duplicate_observation")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_imu", "temporary_loss")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_imu", "gyro_bias")]
    [InlineData("Mavera", "hydronom_usv_mavera_2026", "sensor_imu", "frozen_reading")]
    [InlineData("Derun", "hydronom_uuv_main_2026", "sensor_depth", "temporary_loss")]
    [InlineData("Derun", "hydronom_uuv_main_2026", "sensor_depth", "constant_offset")]
    [InlineData("Derun", "hydronom_uuv_main_2026", "sensor_depth", "measurement_drift")]
    [InlineData("Derun", "hydronom_uuv_main_2026", "sensor_depth", "frozen_reading")]
    public async Task SensorFaultCampaign_CoreSimulationSubsystem_PassesThreeStageProof(
        string family, string profile, string domain, string faultType)
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);
        var sc = new ScenarioDefinition
        {
            ScenarioId = $"sub_{domain}_{faultType}",
            VehicleFamily = family,
            VehicleProfile = profile,
            ExecutionMode = "subsystem_simulation",
            SimulationDurationSec = 10.0,
            TickMs = 50,
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = $"f_{faultType}",
                    Domain = domain,
                    FaultType = faultType,
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.SimulationTimestamp, SimulationTimestampSec = 1.0 },
                    DurationSec = 3.0
                }
            }
        };

        var res = await runner.ExecuteScenarioAsync(sc);
        Assert.Equal(ExecutionScopeKind.CoreSimulationSubsystem, res.ExecutionScope);
        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.Single(res.FaultProofs);
        Assert.True(res.FaultProofs[0].AllThreeStagesProven, res.SummaryReason);
    }

    [Theory]
    [InlineData("reduced_efficiency")]
    [InlineData("asymmetric_output")]
    [InlineData("actuator_unavailable")]
    [InlineData("saturation")]
    [InlineData("response_lag")]
    [InlineData("delayed_response")]
    public async Task VirtualActuatorFaults_CoreSimulationSubsystem_PassesThreeStageProof(string faultType)
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);
        var sc = new ScenarioDefinition
        {
            ScenarioId = $"sub_act_{faultType}",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            ExecutionMode = "subsystem_simulation",
            SimulationDurationSec = 8.0,
            TickMs = 50,
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = $"f_act_{faultType}",
                    Domain = "virtual_actuator",
                    FaultType = faultType,
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.SimulationTimestamp, SimulationTimestampSec = 0.5 },
                    DurationSec = 4.0
                }
            }
        };

        var res = await runner.ExecuteScenarioAsync(sc);
        Assert.Equal(ExecutionScopeKind.CoreSimulationSubsystem, res.ExecutionScope);
        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.True(res.FaultProofs[0].AllThreeStagesProven, res.SummaryReason);
    }

    [Fact]
    public async Task BatteryVoltageSagAndDepletion_CoreSimulationSubsystem_PassesThreeStageProof()
    {
        var paths = RepoLocator.Resolve();
        var runner = new BaselineAndFaultRunner(paths);
        var sc = new ScenarioDefinition
        {
            ScenarioId = "sub_energy_voltage_sag",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            ExecutionMode = "subsystem_simulation",
            SimulationDurationSec = 10.0,
            Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(10, 0, 0) } },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = "f_bat_sag",
                    Domain = "energy",
                    FaultType = "voltage_sag_depletion",
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.TickIndex, TickIndex = 0 }
                }
            }
        };

        var res = await runner.ExecuteScenarioAsync(sc);
        Assert.Equal(TestClassification.PASS, res.Classification);
        Assert.True(res.FaultProofs[0].AllThreeStagesProven);
    }
}

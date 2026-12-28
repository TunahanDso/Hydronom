namespace Hydronom.ResilienceLab.Domain;

public sealed record FaultSupportAssessment(
    bool IsSupported,
    ExecutionScopeKind ExecutionScope,
    string SupportStatus,
    string Reason,
    string? MissingContractReference = null);

/// <summary>
/// Authoritative, honest production capability and fault-support matrix for Hydronom V2.2.
/// Prevents any unsupported fault or unmodeled physical disturbance from ever being silently
/// ignored or falsely reported as PASS.
/// </summary>
public static class CapabilityMatrix
{
    public sealed record CapabilityEntry(
        string Domain,
        string FaultType,
        string ExecutionMode,
        bool Supported,
        ExecutionScopeKind Scope,
        string Notes,
        string? MissingContract = null);

    public static IReadOnlyList<CapabilityEntry> Catalog { get; } = new CapabilityEntry[]
    {
        // --- Sensor GPS/GNSS ---
        new("sensor_gps", "static_loss", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:EnableGps=false (triggers MissionObservabilityGate -> OBSERVABILITY_BLOCKED or ESTIMATE_UNAVAILABLE)."),
        new("sensor_gps", "delayed_observation_age_bias", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Configurable via ActiveDigitalTwin:ObservedAgeBiasMs, but Program.SilSession.cs omits DecisionExplanation (GAP-05) so pure --sil-session yields INCONCLUSIVE."),
        new("sensor_gps", "delayed_observation_age_bias", "runtime_host_hydrust", true, ExecutionScopeKind.ProductionHostWithHydRust,
            "Supported with exact PredictiveDecisionIntegrator.DecisionExplanation capture over real RuntimeAutonomyHost + external hydrust-host OS process."),
        new("sensor_gps", "all_measurements_unavailable", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config with IMU, GPS, Depth, and LiDAR all disabled."),
        new("sensor_gps", "all_measurements_unavailable", "runtime_host_hydrust", true, ExecutionScopeKind.ProductionHostWithHydRust,
            "Supported over real RuntimeAutonomyHost + external hydrust-host with all simulated sensors disabled."),
        new("sensor_gps", "temporary_loss", "sil_session", false, ExecutionScopeKind.None,
            "Mid-mission scheduled GPS dropout is NOT wired into SimGpsSensor or Program.SilSession.cs.",
            "Wire Hydronom.Simulation.Sensors.SensorFaultInjector / SimSensorFaultProfile into SimGpsSensor and SilSession config."),
        new("sensor_gps", "intermittent_loss", "sil_session", false, ExecutionScopeKind.None,
            "Stochastic/intermittent GPS dropout is NOT wired into SimGpsSensor.",
            "Wire SimSensorFaultProfile.DropProbability into SimGpsSensor."),
        new("sensor_gps", "stale_measurement", "sil_session", false, ExecutionScopeKind.None,
            "Raw SimGpsSensor timestamp freezing/stale injection is NOT wired into Runtime --sil-session.",
            "Wire SimSensorFaultProfile.ForceStale into SimGpsSensor."),
        new("sensor_gps", "position_bias", "sil_session", false, ExecutionScopeKind.None,
            "Constant GPS position bias injection is NOT wired into SimGpsSensor.",
            "Wire SensorDisturbanceProfile.ConstantBias into SimGpsSensor."),
        new("sensor_gps", "delayed_observation", "sil_session", false, ExecutionScopeKind.None,
            "Raw FIFO latency buffering on SimGpsSensor is NOT wired into Runtime --sil-session.",
            "Wire SensorFaultInjector.LatencySec into SimGpsSensor."),
        new("sensor_gps", "duplicate_observation", "sil_session", false, ExecutionScopeKind.None,
            "Duplicate GPS sample replay injection is NOT wired into SimGpsSensor.",
            "Add duplicate sequence/timestamp replay mode to SimSensorFaultProfile & SimGpsSensor."),

        // --- Sensor IMU ---
        new("sensor_imu", "static_loss", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:EnableImu=false."),
        new("sensor_imu", "gyro_bias", "sil_session", false, ExecutionScopeKind.None,
            "IMU gyro bias injection is NOT wired into SimImuSensor.",
            "Wire SensorFaultInjector into SimImuSensor."),
        new("sensor_imu", "accel_bias", "sil_session", false, ExecutionScopeKind.None,
            "IMU accelerometer bias injection is NOT wired into SimImuSensor.",
            "Wire SensorFaultInjector into SimImuSensor."),
        new("sensor_imu", "increased_noise", "sil_session", false, ExecutionScopeKind.None,
            "Runtime config does not expose SimImuSensorOptions.NoiseScale in Program.RuntimeTelemetry.cs.",
            "Expose Runtime:TelemetrySummary:Imu:NoiseScale in Program.RuntimeTelemetry.cs."),
        new("sensor_imu", "frozen_reading", "sil_session", false, ExecutionScopeKind.None,
            "IMU frozen/stuck reading is NOT wired into SimImuSensor.",
            "Wire SimSensorFaultProfile.FreezeProbability / SensorFaultKind.Stuck into SimImuSensor."),
        new("sensor_imu", "temporary_loss", "sil_session", false, ExecutionScopeKind.None,
            "Scheduled mid-mission IMU dropout is NOT wired into SimImuSensor.",
            "Wire ScheduledSensorFault into SimImuSensor."),

        // --- Sensor Depth / Pressure ---
        new("sensor_depth", "static_loss", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:EnableDepth=false."),
        new("sensor_depth", "temporary_loss", "sil_session", false, ExecutionScopeKind.None,
            "Scheduled mid-mission depth/altitude dropout is NOT wired into SimDepthSensor.",
            "Wire ScheduledSensorFault into SimDepthSensor."),
        new("sensor_depth", "constant_offset", "sil_session", false, ExecutionScopeKind.None,
            "Constant depth/pressure offset is NOT wired into SimDepthSensor.",
            "Wire SensorDisturbanceProfile.ConstantBias into SimDepthSensor."),
        new("sensor_depth", "measurement_drift", "sil_session", false, ExecutionScopeKind.None,
            "Depth/pressure random-walk drift is NOT wired into SimDepthSensor.",
            "Wire SensorDisturbanceProfile.RandomWalkStdDevPerSqrtSec into SimDepthSensor."),
        new("sensor_depth", "frozen_reading", "sil_session", false, ExecutionScopeKind.None,
            "Frozen depth reading is NOT wired into SimDepthSensor.",
            "Wire SensorFaultKind.Stuck into SimDepthSensor."),

        // --- Sensor LiDAR ---
        new("sensor_lidar", "range_noise", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:Lidar:NoiseMeters."),
        new("sensor_lidar", "static_loss", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via VehicleProfile:SensorSource=Config + Runtime:TelemetrySummary:EnableLidar=false."),
        new("sensor_lidar", "empty_scan", "sil_session", false, ExecutionScopeKind.None,
            "Empty LiDAR scan injection is NOT wired into SimLidarBackend.",
            "Add LiDAR fault injector hook to SimLidarBackend."),
        new("sensor_lidar", "partial_scan", "sil_session", false, ExecutionScopeKind.None,
            "Partial beam dropout in LiDAR scan is NOT wired into SimLidarBackend.",
            "Add beam-mask fault profile to SimLidarBackend."),
        new("sensor_lidar", "stale_scan", "sil_session", false, ExecutionScopeKind.None,
            "Stale LiDAR timestamp injection is NOT wired into SimLidarBackend.",
            "Wire SimSensorFaultProfile.ForceStale into SimLidarBackend."),
        new("sensor_lidar", "missing_frames", "sil_session", false, ExecutionScopeKind.None,
            "Scheduled LiDAR frame drops are NOT wired into SimLidarBackend.",
            "Wire frame drop schedule into SimLidarBackend."),

        // --- Subsystem Simulation (Direct Core/Simulation verification — explicitly NOT --sil-session) ---
        new("sensor_gps", "temporary_loss", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector + CDSE + StateAuthorityManager + MissionObservabilityGate."),
        new("sensor_gps", "intermittent_loss", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector + CDSE + MissionObservabilityGate."),
        new("sensor_gps", "stale_measurement", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production StateAuthorityManager + MissionObservabilityGate."),
        new("sensor_gps", "position_bias", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector + CDSE."),
        new("sensor_gps", "delayed_observation", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector (LatencySec) + StateAuthorityManager."),
        new("sensor_gps", "duplicate_observation", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production CDSE + StateAuthorityManager monotonic timestamp rejection."),
        new("sensor_imu", "gyro_bias", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector."),
        new("sensor_imu", "accel_bias", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector."),
        new("sensor_imu", "increased_noise", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector."),
        new("sensor_imu", "frozen_reading", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector (Stuck)."),
        new("sensor_imu", "temporary_loss", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector + CDSE."),
        new("sensor_depth", "temporary_loss", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector + CDSE."),
        new("sensor_depth", "constant_offset", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector."),
        new("sensor_depth", "measurement_drift", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector (RandomWalk)."),
        new("sensor_depth", "frozen_reading", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production SensorFaultInjector (Stuck)."),

        // --- Virtual Actuators (HYD-RL-04) ---
        new("virtual_actuator", "actuator_unavailable", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via Execution:HydRustHost:LocalVirtualArm=false (hydrust-host vetoes & neutralizes virtual actuation)."),
        new("virtual_actuator", "saturation", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via real hydrust-host ConstrainedAllocator saturation limits & SaturatedMask."),
        new("virtual_actuator", "reduced_efficiency", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported on virtual HR/2 boundary via controlled local LinkProxy (VirtualSimulation domain only)."),
        new("virtual_actuator", "asymmetric_output", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported on virtual HR/2 boundary via controlled local LinkProxy per-channel virtual attenuation."),
        new("virtual_actuator", "response_lag", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported on virtual HR/2 boundary via controlled local LinkProxy 1st-order virtual lag filter."),
        new("virtual_actuator", "reduced_efficiency", "sil_session", false, ExecutionScopeKind.None,
            "Native per-thruster reduced efficiency in hydrust-host is NOT exposed via CLI flags.",
            "Add virtual thruster fault/efficiency CLI or HR/2 simulation-only fault channel, or wire ActuatorDynamicsModel into Runtime."),
        new("virtual_actuator", "asymmetric_output", "sil_session", false, ExecutionScopeKind.None,
            "Native per-thruster asymmetric output fault is NOT wired into Runtime --sil-session.",
            "Wire Hydronom.Simulation.Actuators.ActuatorDynamicsModel into RuntimeHostEngine virtual plant."),
        new("virtual_actuator", "delayed_response", "sil_session", false, ExecutionScopeKind.None,
            "Native actuator response delay/lag (TimeConstantSec) is NOT wired into Runtime --sil-session.",
            "Wire ActuatorDynamicsModel into RuntimeHostEngine virtual plant."),
        new("virtual_actuator", "reduced_efficiency", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production Hydronom.Simulation.Actuators.ActuatorDynamicsModel."),
        new("virtual_actuator", "asymmetric_output", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production ActuatorDynamicsModel (single-channel degraded/loss)."),
        new("virtual_actuator", "actuator_unavailable", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production ActuatorDynamicsModel (TotalLoss)."),
        new("virtual_actuator", "saturation", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production ActuatorDynamicsModel clamping."),
        new("virtual_actuator", "response_lag", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production ActuatorDynamicsModel 1st-order ESC lag (TimeConstantSec)."),
        new("virtual_actuator", "delayed_response", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production ActuatorDynamicsModel (TimeConstantSec)."),

        // --- Process & Link Reliability (HYD-RL-05) ---
        new("process_link", "link_interruption", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy dropping stream mid-mission -> Runtime fail-closed."),
        new("process_link", "link_latency", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy deterministic frame delay."),
        new("process_link", "packet_loss", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy dropping MotionTargetAck frames."),
        new("process_link", "packet_corruption", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy corrupting HR/2 CRC/payload bytes."),
        new("process_link", "missing_response", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy stalling replies -> HYDRUST_HOST_READ_TIMEOUT."),
        new("process_link", "host_unexpected_exit", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local LinkProxy terminating its own child hydrust-host mid-mission."),
        new("process_link", "session_cancellation", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via SilSession:AbortAtTick -> MissionAborted."),
        new("process_link", "clean_shutdown_restart", "live_process_supervision", true, ExecutionScopeKind.ProductionLiveProcessSupervision,
            "Supported via live Hydronom.Runtime.dll + hydrust-host graceful stop/disarm/EOF shutdown, orphan check, and restart."),
        new("process_link", "unexpected_host_kill", "live_process_supervision", true, ExecutionScopeKind.ProductionLiveProcessSupervision,
            "Supported via killing our own spawned hydrust-host PID mid-mission on live Runtime process."),
        new("process_link", "delayed_telemetry", "sil_link_proxy", true, ExecutionScopeKind.ProductionSilWithLinkProxy,
            "Supported via controlled local HR/2 LinkProxy delaying ack telemetry frames."),

        // --- Energy Degradation (HYD-RL-06) ---
        new("energy", "low_initial_battery", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via SilSession:InitialBatteryWh + ActiveDigitalTwin:SilEnergyWh."),
        new("energy", "reduced_capacity", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via scaled InitialBatteryWh and MinReserveBatteryWh."),
        new("energy", "reserve_threshold_crossing", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via MinReserveBatteryWh + EnableEcoCruise -> SIL_ECO_CRUISE_SPEED / SIL_ENERGY_RESERVE / EnergyReserveReached."),
        new("energy", "mission_energy_insufficiency", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via insufficient InitialBatteryWh for mission length -> EnergyReserveReached."),
        new("energy", "unexpected_consumption", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via HiddenPlant drag/mass increase raising propulsion energy draw."),
        new("energy", "voltage_sag_depletion", "subsystem_simulation", true, ExecutionScopeKind.CoreSimulationSubsystem,
            "Verified directly on production BatteryEnergyModel + ActuatorDynamicsModel."),

        // --- Environmental Disturbance (HYD-RL-07) ---
        new("environment", "cross_current", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via Simulation:CurrentEastMps / CurrentNorthMps (applied in ApplyEnvironmentalDisturbance)."),
        new("environment", "changing_current", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via SilSession:CurrentOscillationAmpMps."),
        new("environment", "underwater_current", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via Simulation:CurrentEastMps / CurrentNorthMps + CurrentOscillationAmpMps."),
        new("environment", "ground_slip", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via SilSession:GroundSlipStartSec / GroundSlipEndSec / GroundSlipFactor."),
        new("environment", "crosswind", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via Simulation:CurrentEastMps / CurrentNorthMps aerodynamic flow drag for aerial vehicles."),
        new("environment", "payload_change", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported via Simulation:HiddenPlant:MassScale."),
        new("environment", "reduced_wind", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported for Yelkin sailboat via Simulation:WindNorthMps."),
        new("environment", "oscillating_wind", "sil_session", true, ExecutionScopeKind.ProductionSilTwoProcess,
            "Supported for Yelkin sailboat via SilSession:WindOscillationAmpMps."),
        new("environment", "wind_disturbance_non_sailboat", "sil_session", false, ExecutionScopeKind.None,
            "Simulation:WindNorthMps is ignored for non-sailboat vessels (ApplySailEnvironment checks !HasAnyActiveThruster).",
            "Add aerodynamic wind vector support for surface vessels in Program.SilReserve.cs."),
        new("environment", "buoyancy_variation", "sil_session", false, ExecutionScopeKind.None,
            "Dynamic buoyancy variation is NOT integrated in Program.SyntheticPhysics.cs (IntegrateMarine).",
            "Add buoyancy force / neutralBuoyancyErrorKg perturbation to Runtime synthetic physics."),
        new("environment", "reduced_lateral_grip", "sil_session", false, ExecutionScopeKind.None,
            "Lateral tire grip reduction is NOT exposed as a separate --sil-session parameter on main.",
            "Expose lateral grip / tire friction parameter in SilSession config."),
        new("environment", "variable_rolling_resistance", "sil_session", false, ExecutionScopeKind.None,
            "Variable rolling resistance schedule is NOT exposed in --sil-session on main.",
            "Expose time-varying rolling resistance in SilSession config."),
        new("environment", "wind_direction_change", "sil_session", false, ExecutionScopeKind.None,
            "ApplySailEnvironment only accepts scalar WindNorthMps (no WindEastMps / wind heading rotation).",
            "Add Simulation:WindEastMps and wind heading vector to Program.SilReserve.cs."),
        new("environment", "wind_measurement_uncertainty", "sil_session", false, ExecutionScopeKind.None,
            "No wind sensor noise/bias model exists in Runtime.",
            "Add SimWindSensor backend with configurable bias/noise.")
    };

    public static FaultSupportAssessment AssessScenario(ScenarioDefinition scenario)
    {
        if (scenario.IsBaselineOnly)
        {
            var scope = ResolveScope(scenario.ExecutionMode);
            return new FaultSupportAssessment(
                IsSupported: true,
                ExecutionScope: scope,
                SupportStatus: "SUPPORTED",
                Reason: "Baseline reference scenario (no injected faults).");
        }

        // Check every fault in the scenario; if ANY fault is unsupported, the scenario is UNSUPPORTED.
        var unsupportedReasons = new List<string>();
        var missingContracts = new List<string>();
        ExecutionScopeKind effectiveScope = ResolveScope(scenario.ExecutionMode);

        foreach (var fault in scenario.Faults)
        {
            var match = Catalog.FirstOrDefault(e =>
                string.Equals(e.Domain, fault.Domain, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.FaultType, fault.FaultType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.ExecutionMode, scenario.ExecutionMode, StringComparison.OrdinalIgnoreCase));

        // sil_link_proxy and runtime_host_hydrust execute the same RuntimeHostEngine stack as sil_session.
            if (match is null && scenario.ExecutionMode.Equals("sil_link_proxy", StringComparison.OrdinalIgnoreCase))
            {
                match = Catalog.FirstOrDefault(e =>
                    string.Equals(e.Domain, fault.Domain, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.FaultType, fault.FaultType, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.ExecutionMode, "sil_session", StringComparison.OrdinalIgnoreCase));
            }
            if (match is null && scenario.ExecutionMode.Equals("runtime_host_hydrust", StringComparison.OrdinalIgnoreCase))
            {
                match = Catalog.FirstOrDefault(e =>
                    string.Equals(e.Domain, fault.Domain, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.FaultType, fault.FaultType, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.ExecutionMode, "sil_session", StringComparison.OrdinalIgnoreCase));
            }

            if (match is null)
            {
                unsupportedReasons.Add(
                    $"Fault '{fault.FaultId}' ({fault.Domain}/{fault.FaultType}) is not registered as supported for executionMode '{scenario.ExecutionMode}'.");
                missingContracts.Add(
                    $"Missing runtime/simulation contract for {fault.Domain}/{fault.FaultType} in {scenario.ExecutionMode}.");
                continue;
            }

            if (!match.Supported)
            {
                unsupportedReasons.Add($"Fault '{fault.FaultId}' ({fault.Domain}/{fault.FaultType}): {match.Notes}");
                if (!string.IsNullOrWhiteSpace(match.MissingContract))
                    missingContracts.Add(match.MissingContract);
                continue;
            }

            // Vehicle-family physical realism checks: never allow unmodeled physics to pretend to work!
            if (string.Equals(fault.Domain, "environment", StringComparison.OrdinalIgnoreCase))
            {
                if (fault.FaultType is "reduced_wind" or "oscillating_wind" &&
                    !string.Equals(scenario.VehicleFamily, "Yelkin", StringComparison.OrdinalIgnoreCase))
                {
                    unsupportedReasons.Add(
                        $"Fault '{fault.FaultId}' ({fault.FaultType}) uses Simulation:WindNorthMps which Runtime only applies to sailboat profiles (Yelkin), not '{scenario.VehicleFamily}'.");
                    missingContracts.Add("Expose non-sailboat aerodynamic wind disturbance in RuntimeHostEngine.");
                }
            }

            if (match.Scope == ExecutionScopeKind.ProductionSilWithLinkProxy)
                effectiveScope = ExecutionScopeKind.ProductionSilWithLinkProxy;
        }

        if (unsupportedReasons.Count > 0)
        {
            return new FaultSupportAssessment(
                IsSupported: false,
                ExecutionScope: ExecutionScopeKind.None,
                SupportStatus: "UNSUPPORTED",
                Reason: string.Join(" | ", unsupportedReasons),
                MissingContractReference: string.Join(" | ", missingContracts.Distinct()));
        }

        return new FaultSupportAssessment(
            IsSupported: true,
            ExecutionScope: effectiveScope,
            SupportStatus: "SUPPORTED",
            Reason: $"All {scenario.Faults.Count} fault(s) supported under '{scenario.ExecutionMode}'.");
    }

    private static ExecutionScopeKind ResolveScope(string executionMode) => executionMode.ToLowerInvariant() switch
    {
        "sil_session" => ExecutionScopeKind.ProductionSilTwoProcess,
        "sil_link_proxy" => ExecutionScopeKind.ProductionSilWithLinkProxy,
        "live_process_supervision" => ExecutionScopeKind.ProductionLiveProcessSupervision,
        "runtime_host_hydrust" => ExecutionScopeKind.ProductionHostWithHydRust,
        "subsystem_simulation" => ExecutionScopeKind.CoreSimulationSubsystem,
        _ => ExecutionScopeKind.None
    };
}

using System;
using System.Collections.Generic;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Runtime.Sensors.Faults;
using Hydronom.Simulation.Dynamics;
using Microsoft.Extensions.Configuration;

partial class Program
{
    internal readonly record struct EnvironmentalDisturbanceStepBreakdown(
        GroundTirePhysics.GroundTireForceBreakdown? GroundTire,
        AerialFlightPhysics.AerialFlightForceBreakdown? AerialFlight,
        Vec3 FlowDisturbanceBodyN,
        Vec3 WaterCurrentWorldMps,
        double GroundSlipFactor,
        PlantStepReport? Plant = null);

    internal sealed record RuntimePhysicsStepDiagnostics(
        VehicleState PreStepState,
        Vec3 RawActuatorForceBodyN,
        Vec3 RawActuatorTorqueBodyNm,
        SailboatDynamicsEvaluation? SailEvaluation,
        EnvironmentalDisturbanceStepBreakdown EnvironmentDisturbance,
        VehicleState.MarineIntegrationDiagnostics Integration,
        bool IsPlanarSurfaceOrGround,
        bool IsAerialMedium);

    /// <summary>
    /// Dedicated partial extension for scheduled simulation sensor fault configuration, fail-closed
    /// startup validation, and single-source-of-truth P05 versioned physics + fault telemetry snapshots.
    /// Isolated from <c>Program.SilSession.cs</c> to prevent cross-team merge conflicts.
    /// </summary>
    private static SensorFaultScheduleConfig ParseAndValidateSimSensorFaultSchedule(IConfiguration config)
    {
        var schedule = SensorFaultScheduleConfig.ParseFromConfiguration(config);
        SensorFaultScheduleConfig.ValidateSimulationOnlyModeOrThrow(config, schedule);
        return schedule;
    }

    internal sealed partial class RuntimeHostEngine
    {
        private RuntimePhysicsStepDiagnostics? _lastPhysicsStepDiagnostics;

        public SensorFaultAuditRecorder? SensorFaultAudit => _runtimeTelemetryRuntime?.FaultAudit;

        public SensorFaultTelemetrySnapshotV1? CaptureSensorFaultTelemetrySnapshot() =>
            _runtimeTelemetryRuntime?.FaultAudit?.BuildSnapshot(_timeSource.Elapsed.TotalSeconds);

        private void RecordLastPhysicsStepDiagnostics(
            VehicleState preState,
            Vec3 rawActuatorForceBody,
            Vec3 rawActuatorTorqueBody,
            SailboatDynamicsEvaluation? sailEval,
            EnvironmentalDisturbanceStepBreakdown envDisturbance,
            VehicleState.MarineIntegrationDiagnostics marineDiag,
            bool isPlanarSurfaceOrGround,
            bool isAerialMedium)
        {
            _lastPhysicsStepDiagnostics = new RuntimePhysicsStepDiagnostics(
                PreStepState: preState,
                RawActuatorForceBodyN: rawActuatorForceBody,
                RawActuatorTorqueBodyNm: rawActuatorTorqueBody,
                SailEvaluation: sailEval,
                EnvironmentDisturbance: envDisturbance,
                Integration: marineDiag,
                IsPlanarSurfaceOrGround: isPlanarSurfaceOrGround,
                IsAerialMedium: isAerialMedium);
        }

        private static Vec3ContractV1 ToContract(Vec3 v) => new(v.X, v.Y, v.Z);

        /// <summary>
        /// Captures a versioned <see cref="PhysicsTelemetryV1"/> snapshot directly from the single-source-of-truth
        /// <see cref="RuntimePhysicsStepDiagnostics"/> recorded during the actual physics integration step.
        /// Never runs a second independent physics model and never disguises inapplicable or uncomputed
        /// components as physical zeros (classified explicitly via <see cref="TelemetryValueKindV1"/>).
        /// </summary>
        public PhysicsTelemetryV1? CapturePhysicsTelemetrySnapshot()
        {
            if (LastStepResult is not { } step)
                return null;

            double massKg = _activeVehicleContext.Profile?.Physical.Mass.MassKg ?? _physics.MassKg;
            var inertia = _activeVehicleContext.Profile?.Physical.Mass.InertiaKgM2 ?? _physics.Inertia;
            string medium = _activeVehicleContext.Profile?.Simulation.Medium.ToString() ?? "SurfaceWater";
            double g = _world.GravityMps2 > 0.0 ? _world.GravityMps2 : 9.80665;
            var st = step.State;

            var diag = _lastPhysicsStepDiagnostics;
            var ori = diag?.PreStepState.Orientation ?? st.Orientation;

            var componentKinds = new Dictionary<string, TelemetryValueKindV1>(StringComparer.Ordinal);
            var energyKinds = new Dictionary<string, TelemetryValueKindV1>(StringComparer.Ordinal);
            var provenance = new List<TelemetryFieldProvenanceV1>();

            // Gravity & Buoyancy (truthful representation of what was applied in this medium)
            Vec3 gravWorld = new(0.0, 0.0, -massKg * g);
            Vec3 buoyWorld = Vec3.Zero;
            double? submersionFraction = null;

            var plant = diag?.EnvironmentDisturbance.Plant;
            if (plant is not null && medium is "SurfaceWater" or "Underwater" && plant?.GravityWorldN.Length > 0)
            {
                (gravWorld, buoyWorld, submersionFraction) = (plant.GravityWorldN, plant.BuoyancyWorldN, Math.Min(1.0, plant.SubmergedShare));
                componentKinds["GravityForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["BuoyancyForceWorldN"] = TelemetryValueKindV1.Computed;
            }
            else if (diag?.EnvironmentDisturbance.AerialFlight is { } af)
            {
                gravWorld = ori.BodyToWorld(af.GravityForceBodyN);
                componentKinds["GravityForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["BuoyancyForceWorldN"] = TelemetryValueKindV1.NotApplicable;
            }
            else if (medium is "SurfaceWater" or "Underwater")
            {
                var buoy = _activeVehicleContext.Profile?.Physical.Buoyancy;
                if (buoy is not null && buoy.Enabled && buoy.DisplacedVolumeM3 > 0.0)
                {
                    double rho = buoy.FluidDensityKgM3 > 0.0 ? buoy.FluidDensityKgM3 : _world.WaterDensityKgM3;
                    double depth = _world.SurfaceZ - st.Position.Z;
                    double hullH = Math.Max(0.10, _activeVehicleContext.Profile?.Physical.HeightM ?? 0.35);
                    double frac = medium == "Underwater" && depth > 0.0
                        ? 1.0
                        : Math.Clamp((depth + 0.5 * hullH) / hullH, 0.0, 1.0);
                    submersionFraction = frac;
                    buoyWorld = new Vec3(0.0, 0.0, rho * buoy.DisplacedVolumeM3 * frac * g);
                    componentKinds["GravityForceWorldN"] = TelemetryValueKindV1.Estimated;
                    componentKinds["BuoyancyForceWorldN"] = TelemetryValueKindV1.Estimated;
                }
                else
                {
                    buoyWorld = new Vec3(0.0, 0.0, -gravWorld.Z);
                    submersionFraction = 1.0;
                    componentKinds["GravityForceWorldN"] = TelemetryValueKindV1.Estimated;
                    componentKinds["BuoyancyForceWorldN"] = TelemetryValueKindV1.Estimated;
                }
            }
            else
            {
                // Ground or other non-buoyant medium
                componentKinds["GravityForceWorldN"] = TelemetryValueKindV1.Estimated;
                componentKinds["BuoyancyForceWorldN"] = TelemetryValueKindV1.NotApplicable;
            }

            // Actuator forces & torques directly from gated actuation input
            Vec3 actForceBody = diag?.RawActuatorForceBodyN ?? step.ForceBody;
            Vec3 actTorqueBody = diag?.RawActuatorTorqueBodyNm ?? step.TorqueBody;
            Vec3 actForceWorld = ori.BodyToWorld(actForceBody);
            componentKinds["ActuatorForceWorldN"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            componentKinds["ActuatorTorqueBodyNm"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;

            // Domain-specific decomposed forces & moments from the ACTUAL physics call chain
            Vec3 dragWorld = diag?.Integration.StepWeightedDragForceWorldN ?? Vec3.Zero;
            Vec3 dampTorqueBody = diag?.Integration.StepWeightedAngularDampingTorqueBodyNm ?? Vec3.Zero;
            Vec3 sailForceWorld = Vec3.Zero;
            Vec3? rudderForceWorld = null;
            Vec3? liftForceWorld = null;
            Vec3 groundContactWorld = Vec3.Zero;
            Vec3? groundReactionWorld = null;
            Vec3? tractionWorld = null;
            Vec3? rollingResistanceWorld = null;
            Vec3 restoringTorqueBody = Vec3.Zero;
            Vec3 envDisturbanceWorld = diag is not null
                ? ori.BodyToWorld(diag.EnvironmentDisturbance.FlowDisturbanceBodyN)
                : Vec3.Zero;

            double dragLossW = diag is not null && diag.Integration.DeltaTimeSec > 0.0
                ? diag.Integration.DragDissipationEnergyJ / diag.Integration.DeltaTimeSec
                : 0.0;
            double rollingLossW = 0.0;
            double? dragEnergyJ = diag?.Integration.DragDissipationEnergyJ;
            double? rollingEnergyJ = null;
            string physicsModelName = "VehiclePlant";

            // Sailboat dynamics (exact outputs from SailboatDynamicsModel.ComputeWrench)
            if (diag?.SailEvaluation is { } sail)
            {
                physicsModelName = "SailboatDynamicsModel+VehiclePlant";
                sailForceWorld = ori.BodyToWorld(new Vec3(sail.SailDriveForceBodyN, sail.SailHeelForceBodyN, 0.0));
                Vec3 hullKeelDragWorld = ori.BodyToWorld(new Vec3(sail.HullSurgeDragBodyN, sail.KeelLateralForceBodyN, 0.0));
                dragWorld += hullKeelDragWorld;
                rudderForceWorld = ori.BodyToWorld(new Vec3(0.0, sail.RudderYawTorqueNm / 1.5, 0.0));
                restoringTorqueBody = new Vec3(sail.RollTorqueBodyNm, 0.0, 0.0);
                actTorqueBody = new Vec3(0.0, 0.0, sail.RudderYawTorqueNm);
                dragLossW += sail.HydroDragPowerLossW;
                dragEnergyJ = (dragEnergyJ ?? 0.0) + sail.HydroDragPowerLossW * diag.Integration.DeltaTimeSec;

                componentKinds["SailWindForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["RudderForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["RestoringTorqueBodyNm"] = TelemetryValueKindV1.Computed;
                componentKinds["HydroAeroDragForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["GroundContactForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["LiftForceWorldN"] = TelemetryValueKindV1.NotApplicable;
            }
            else if (diag?.EnvironmentDisturbance.GroundTire is { } ground)
            {
                physicsModelName = "VehiclePlant.Ground";
                tractionWorld = ori.BodyToWorld(ground.EffectiveTractionForceBodyN);
                Vec3 lateralWorld = ori.BodyToWorld(ground.LateralCorneringForceBodyN);
                rollingResistanceWorld = ori.BodyToWorld(ground.RollingResistanceForceBodyN);
                groundReactionWorld = plant?.GroundReactionWorldN ?? new Vec3(0.0, 0.0, massKg * g);
                groundContactWorld = groundReactionWorld.Value + lateralWorld;
                rollingLossW = ground.RollingResistancePowerLossW;
                rollingEnergyJ = rollingLossW * diag.Integration.DeltaTimeSec;
                dragLossW += ground.LateralSlipPowerLossW;
                dragEnergyJ = (dragEnergyJ ?? 0.0) + ground.LateralSlipPowerLossW * diag.Integration.DeltaTimeSec;

                componentKinds["GroundContactForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["GroundReactionForceWorldN"] = plant is null ? TelemetryValueKindV1.Estimated : TelemetryValueKindV1.Computed;
                componentKinds["TractionForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["RollingResistanceForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["HydroAeroDragForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["SailWindForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["RudderForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["LiftForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["RestoringTorqueBodyNm"] = TelemetryValueKindV1.NotApplicable;
            }
            else if (diag?.EnvironmentDisturbance.AerialFlight is { } aerial)
            {
                physicsModelName = "VehiclePlant.Air";
                dragWorld += ori.BodyToWorld(aerial.AeroDragForceBodyN);
                dragLossW += aerial.AeroDragPowerLossW;
                dragEnergyJ = (dragEnergyJ ?? 0.0) + aerial.AeroDragPowerLossW * diag.Integration.DeltaTimeSec;
                // Rotor lift is vertical actuator thrust in body frame; wing lift is NotApplicable in hover helper
                liftForceWorld = ori.BodyToWorld(new Vec3(0.0, 0.0, actForceBody.Z));

                componentKinds["HydroAeroDragForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["LiftForceWorldN"] = TelemetryValueKindV1.Computed;
                componentKinds["GroundContactForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["SailWindForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["RudderForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["RestoringTorqueBodyNm"] = TelemetryValueKindV1.NotApplicable;
            }
            else
            {
                componentKinds["HydroAeroDragForceWorldN"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
                componentKinds["GroundContactForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["SailWindForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["RudderForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                componentKinds["LiftForceWorldN"] = TelemetryValueKindV1.NotApplicable;
                restoringTorqueBody = plant?.RestoringTorqueBodyNm ?? Vec3.Zero;
                componentKinds["RestoringTorqueBodyNm"] = plant is null ? TelemetryValueKindV1.Unavailable : TelemetryValueKindV1.Computed;
            }

            componentKinds["EnvironmentalDisturbanceForceWorldN"] =
                diag is not null && diag.EnvironmentDisturbance.FlowDisturbanceBodyN.Length > 0.0
                    ? TelemetryValueKindV1.Computed
                    : TelemetryValueKindV1.NotApplicable;
            componentKinds["DampingTorqueBodyNm"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            componentKinds["TotalForceWorldN"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            componentKinds["TotalTorqueBodyNm"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;

            // Exact integrator-applied step-weighted total force & torque (Single Source of Truth!)
            Vec3 totalForceWorld = diag is not null ? diag.Integration.StepWeightedNetForceWorldN : actForceWorld;
            Vec3 totalTorqueBody = diag is not null ? diag.Integration.StepWeightedNetTorqueBodyNm : actTorqueBody;

            var wRad = new Vec3(
                st.AngularVelocity.X * (Math.PI / 180.0),
                st.AngularVelocity.Y * (Math.PI / 180.0),
                st.AngularVelocity.Z * (Math.PI / 180.0));
            double vSq = st.LinearVelocity.Length * st.LinearVelocity.Length;
            double keTrans = 0.5 * massKg * vSq;
            double keRot = 0.5 * (inertia.X * wRad.X * wRad.X + inertia.Y * wRad.Y * wRad.Y + inertia.Z * wRad.Z * wRad.Z);
            double pe = massKg * g * st.Position.Z;
            double? extMechWorkJ = diag?.Integration.ExternalMechanicalWorkJ;
            double mechPowerW = diag is not null && diag.Integration.DeltaTimeSec > 0.0
                ? Math.Abs(diag.Integration.ExternalMechanicalWorkJ / diag.Integration.DeltaTimeSec)
                : Math.Abs(Vec3.Dot(actForceWorld, st.LinearVelocity)) + Math.Abs(Vec3.Dot(actTorqueBody, wRad));

            energyKinds["HydroAeroDragLossW"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            energyKinds["RollingResistanceLossW"] = diag?.EnvironmentDisturbance.GroundTire is not null
                ? TelemetryValueKindV1.Computed
                : TelemetryValueKindV1.NotApplicable;
            energyKinds["ActuatorMechanicalPowerW"] = diag is not null ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            energyKinds["DragDissipationEnergyJ"] = dragEnergyJ.HasValue ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            energyKinds["RollingResistanceEnergyJ"] = rollingEnergyJ.HasValue ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.NotApplicable;
            energyKinds["ActuatorMechanicalWorkJ"] = extMechWorkJ.HasValue ? TelemetryValueKindV1.Computed : TelemetryValueKindV1.Unavailable;
            energyKinds["PropulsionElectricalEnergyWh"] = TelemetryValueKindV1.Unavailable;
            energyKinds["BatteryStateOfCharge"] = TelemetryValueKindV1.Unavailable;
            energyKinds["AuxiliaryLoadPowerW"] = TelemetryValueKindV1.Unavailable;
            energyKinds["ComputingLoadPowerW"] = TelemetryValueKindV1.Unavailable;
            energyKinds["LearningEnergyWh"] = TelemetryValueKindV1.Unavailable;
            energyKinds["RegenerativeEnergyWh"] = TelemetryValueKindV1.NotApplicable;

            provenance.Add(new TelemetryFieldProvenanceV1("ForcesAndMoments.TotalForceWorldN", componentKinds["TotalForceWorldN"], "N", physicsModelName));
            provenance.Add(new TelemetryFieldProvenanceV1("ForcesAndMoments.TotalTorqueBodyNm", componentKinds["TotalTorqueBodyNm"], "N*m", physicsModelName));
            provenance.Add(new TelemetryFieldProvenanceV1("EnergyAndLosses.HydroAeroDragLossW", energyKinds["HydroAeroDragLossW"], "W", physicsModelName));
            provenance.Add(new TelemetryFieldProvenanceV1("EnergyAndLosses.RollingResistanceLossW", energyKinds["RollingResistanceLossW"], "W", physicsModelName));
            provenance.Add(new TelemetryFieldProvenanceV1("EnergyAndLosses.BatteryStateOfCharge", TelemetryValueKindV1.Unavailable, "ratio[0..1]", "unmodeled_in_runtime_synthetic_loop"));

            double curE = DynamicCurrentEastOverride ?? _world.CurrentWorld.X;
            double curN = DynamicCurrentNorthOverride ?? _world.CurrentWorld.Y;
            double windN = DynamicWindNorthOverride ?? LastWindNorthMps;

            IntegratorTelemetrySummaryV1? integratorSummary = diag is not null
                ? new IntegratorTelemetrySummaryV1(
                    Method: diag.Integration.IntegratorMethod,
                    DeltaTimeSec: diag.Integration.DeltaTimeSec,
                    SubStepCount: diag.Integration.SubStepCount,
                    InstantaneousInitialForceWorldN: ToContract(diag.Integration.InitialInstantaneousForceWorldN),
                    StepWeightedForceWorldN: ToContract(diag.Integration.StepWeightedNetForceWorldN),
                    InstantaneousInitialTorqueBodyNm: ToContract(diag.Integration.InitialInstantaneousTorqueBodyNm),
                    StepWeightedTorqueBodyNm: ToContract(diag.Integration.StepWeightedNetTorqueBodyNm),
                    AggregationSemantics: "substep_time_averaged_rk4_stages; initial_derivative_preserved_separately")
                : null;

            return new PhysicsTelemetryV1(
                SchemaVersion: PhysicsTelemetryV1.CurrentSchemaVersion,
                SimTimeSec: _timeSource.Elapsed.TotalSeconds,
                TickIndex: step.TickIndex,
                VehicleId: step.VehicleId,
                ProfileId: step.ActiveProfileId,
                Medium: medium,
                WorldFrameId: "map",
                BodyFrameId: "base_link",
                ForcesAndMoments: new ForceMomentBreakdownV1(
                    GravityForceWorldN: ToContract(gravWorld),
                    BuoyancyForceWorldN: ToContract(buoyWorld),
                    ActuatorForceWorldN: ToContract(actForceWorld),
                    HydroAeroDragForceWorldN: ToContract(dragWorld),
                    GroundContactForceWorldN: ToContract(groundContactWorld),
                    SailWindForceWorldN: ToContract(sailForceWorld),
                    TotalForceWorldN: ToContract(totalForceWorld),
                    ActuatorTorqueBodyNm: ToContract(actTorqueBody),
                    RestoringTorqueBodyNm: ToContract(restoringTorqueBody),
                    DampingTorqueBodyNm: ToContract(dampTorqueBody),
                    TotalTorqueBodyNm: ToContract(totalTorqueBody),
                    RudderForceWorldN: rudderForceWorld.HasValue ? ToContract(rudderForceWorld.Value) : null,
                    LiftForceWorldN: liftForceWorld.HasValue ? ToContract(liftForceWorld.Value) : null,
                    GroundReactionForceWorldN: groundReactionWorld.HasValue ? ToContract(groundReactionWorld.Value) : null,
                    TractionForceWorldN: tractionWorld.HasValue ? ToContract(tractionWorld.Value) : null,
                    RollingResistanceForceWorldN: rollingResistanceWorld.HasValue ? ToContract(rollingResistanceWorld.Value) : null,
                    EnvironmentalDisturbanceForceWorldN: diag is not null && diag.EnvironmentDisturbance.FlowDisturbanceBodyN.Length > 0.0
                        ? ToContract(envDisturbanceWorld)
                        : null,
                    ComponentKinds: componentKinds),
                EnergyAndLosses: new EnergyLossBreakdownV1(
                    HydroAeroDragLossW: dragLossW,
                    RollingResistanceLossW: rollingLossW,
                    ActuatorMechanicalPowerW: mechPowerW,
                    TranslationalKineticEnergyJ: keTrans,
                    RotationalKineticEnergyJ: keRot,
                    GravitationalPotentialEnergyJ: pe,
                    AllPhysicalLossesModeled: false,
                    UnmodeledLossComponents: new[]
                    {
                        "battery_internal_resistance_i2r",
                        "esc_switching_thermal_loss",
                        "auxiliary_and_compute_hotel_loads",
                        "ambient_hull_fouling_and_wave_radiation"
                    },
                    DragDissipationEnergyJ: dragEnergyJ,
                    RollingResistanceEnergyJ: rollingEnergyJ,
                    ActuatorMechanicalWorkJ: extMechWorkJ,
                    PropulsionElectricalEnergyWh: null,
                    ActuatorEfficiency: null,
                    BatteryStateOfCharge: null,
                    AuxiliaryLoadPowerW: null,
                    ComputingLoadPowerW: null,
                    LearningEnergyWh: null,
                    RegenerativeEnergyWh: null,
                    EnergyKinds: energyKinds),
                Environment: new EnvironmentStateSummaryV1(
                    WaterCurrentWorldMps: new Vec3ContractV1(curE, curN, 0.0),
                    WindWorldMps: new Vec3ContractV1(0.0, windN, 0.0),
                    SurfaceElevationZM: medium is "SurfaceWater" or "Underwater" ? _world.SurfaceZ : null,
                    HydrostaticPressureKPa: medium is "SurfaceWater" or "Underwater"
                        ? 101.325 + Math.Max(0.0, _world.SurfaceZ - st.Position.Z) * _world.WaterDensityKgM3 * g * 1e-3
                        : null,
                    SubmersionFraction: submersionFraction,
                    TerrainSlopeDeg: null,
                    TerrainFrictionMu: diag?.EnvironmentDisturbance.GroundTire is { } gt ? gt.GripScale : null),
                SensorFaults: CaptureSensorFaultTelemetrySnapshot(),
                Integrator: integratorSummary,
                PhysicsModelName: physicsModelName,
                FieldProvenance: provenance);
        }
    }
}

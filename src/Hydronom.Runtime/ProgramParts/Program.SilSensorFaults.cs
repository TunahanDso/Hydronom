using System;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Runtime.Sensors.Faults;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Dedicated partial extension for scheduled simulation sensor fault configuration, fail-closed
    /// startup validation, and P2 versioned physics + fault telemetry snapshots.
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
        public SensorFaultAuditRecorder? SensorFaultAudit => _runtimeTelemetryRuntime?.FaultAudit;

        public SensorFaultTelemetrySnapshotV1? CaptureSensorFaultTelemetrySnapshot() =>
            _runtimeTelemetryRuntime?.FaultAudit?.BuildSnapshot(_timeSource.Elapsed.TotalSeconds);

        /// <summary>
        /// Captures a versioned <see cref="PhysicsTelemetryV1"/> snapshot from the latest executed
        /// simulation step and active scheduled sensor fault audit state.
        /// </summary>
        public PhysicsTelemetryV1? CapturePhysicsTelemetrySnapshot()
        {
            if (LastStepResult is not { } step)
                return null;

            double massKg = _activeVehicleContext.Profile?.Physical.Mass.MassKg ?? _physics.MassKg;
            var inertia = _activeVehicleContext.Profile?.Physical.Mass.InertiaKgM2 ?? _physics.Inertia;
            string medium = _activeVehicleContext.Profile?.Simulation.Medium.ToString() ?? "SurfaceWater";

            var st = step.State;
            var actForceWorld = st.Orientation.BodyToWorld(step.ForceBody);
            double g = _world.GravityMps2 > 0.0 ? _world.GravityMps2 : 9.80665;
            var gravWorld = new Vec3(0.0, 0.0, -massKg * g);

            double curE = DynamicCurrentEastOverride ?? _world.CurrentWorld.X;
            double curN = DynamicCurrentNorthOverride ?? _world.CurrentWorld.Y;
            double windN = DynamicWindNorthOverride ?? LastWindNorthMps;
            var flowWorld = medium is "SurfaceWater" or "Underwater"
                ? new Vec3(curE, curN, 0.0)
                : new Vec3(0.0, windN, 0.0);

            var vRelWorld = st.LinearVelocity - flowWorld;
            var vRelBody = st.Orientation.WorldToBody(vRelWorld);
            var wRad = new Vec3(
                st.AngularVelocity.X * (Math.PI / 180.0),
                st.AngularVelocity.Y * (Math.PI / 180.0),
                st.AngularVelocity.Z * (Math.PI / 180.0));

            // Exact linear + quadratic body-frame drag matching the Runtime 6-DoF integrator
            var linDrag = _physics.LinearDragBody;
            var quadDrag = _physics.QuadraticDragBody;
            var dragBody = new Vec3(
                -(linDrag.X * vRelBody.X + quadDrag.X * Math.Abs(vRelBody.X) * vRelBody.X),
                -(linDrag.Y * vRelBody.Y + quadDrag.Y * Math.Abs(vRelBody.Y) * vRelBody.Y),
                -(linDrag.Z * vRelBody.Z + quadDrag.Z * Math.Abs(vRelBody.Z) * vRelBody.Z));
            var dragWorld = st.Orientation.BodyToWorld(dragBody);

            var angLin = _physics.AngularLinearDragBody;
            var angQuad = _physics.AngularQuadraticDragBody;
            var dampTorqueBody = new Vec3(
                -(angLin.X * wRad.X + angQuad.X * Math.Abs(wRad.X) * wRad.X),
                -(angLin.Y * wRad.Y + angQuad.Y * Math.Abs(wRad.Y) * wRad.Y),
                -(angLin.Z * wRad.Z + angQuad.Z * Math.Abs(wRad.Z) * wRad.Z));

            double buoyancyZ = 0.0;
            double? submersionFraction = null;
            if (medium is "SurfaceWater" or "Underwater")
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
                    buoyancyZ = rho * buoy.DisplacedVolumeM3 * frac * g;
                }
                else
                {
                    buoyancyZ = -gravWorld.Z;
                    submersionFraction = 1.0;
                }
            }

            var buoyWorld = new Vec3(0.0, 0.0, buoyancyZ);
            var totalForceWorld = actForceWorld + dragWorld + gravWorld + buoyWorld;
            var totalTorqueBody = step.TorqueBody + dampTorqueBody;

            double vSq = st.LinearVelocity.Length * st.LinearVelocity.Length;
            double keTrans = 0.5 * massKg * vSq;
            double keRot = 0.5 * (inertia.X * wRad.X * wRad.X + inertia.Y * wRad.Y * wRad.Y + inertia.Z * wRad.Z * wRad.Z);
            double pe = massKg * g * st.Position.Z;
            double dragPowerLossW = Math.Max(0.0, -Vec3.Dot(dragBody, vRelBody) - Vec3.Dot(dampTorqueBody, wRad));
            double mechPowerW = Math.Abs(Vec3.Dot(actForceWorld, st.LinearVelocity)) +
                                Math.Abs(Vec3.Dot(step.TorqueBody, wRad));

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
                    GravityForceWorldN: new Vec3ContractV1(gravWorld.X, gravWorld.Y, gravWorld.Z),
                    BuoyancyForceWorldN: new Vec3ContractV1(buoyWorld.X, buoyWorld.Y, buoyWorld.Z),
                    ActuatorForceWorldN: new Vec3ContractV1(actForceWorld.X, actForceWorld.Y, actForceWorld.Z),
                    HydroAeroDragForceWorldN: new Vec3ContractV1(dragWorld.X, dragWorld.Y, dragWorld.Z),
                    GroundContactForceWorldN: new Vec3ContractV1(0, 0, 0),
                    SailWindForceWorldN: new Vec3ContractV1(0, 0, 0),
                    TotalForceWorldN: new Vec3ContractV1(totalForceWorld.X, totalForceWorld.Y, totalForceWorld.Z),
                    ActuatorTorqueBodyNm: new Vec3ContractV1(step.TorqueBody.X, step.TorqueBody.Y, step.TorqueBody.Z),
                    RestoringTorqueBodyNm: new Vec3ContractV1(0, 0, 0),
                    DampingTorqueBodyNm: new Vec3ContractV1(dampTorqueBody.X, dampTorqueBody.Y, dampTorqueBody.Z),
                    TotalTorqueBodyNm: new Vec3ContractV1(totalTorqueBody.X, totalTorqueBody.Y, totalTorqueBody.Z)),
                EnergyAndLosses: new EnergyLossBreakdownV1(
                    HydroAeroDragLossW: dragPowerLossW,
                    RollingResistanceLossW: 0.0,
                    ActuatorMechanicalPowerW: mechPowerW,
                    TranslationalKineticEnergyJ: keTrans,
                    RotationalKineticEnergyJ: keRot,
                    GravitationalPotentialEnergyJ: pe,
                    AllPhysicalLossesModeled: false,
                    UnmodeledLossComponents: new[]
                    {
                        "battery_internal_resistance_i2r",
                        "esc_switching_thermal_loss",
                        "ambient_hull_fouling_and_drag_heat"
                    }),
                Environment: new EnvironmentStateSummaryV1(
                    WaterCurrentWorldMps: new Vec3ContractV1(curE, curN, 0.0),
                    WindWorldMps: new Vec3ContractV1(0.0, windN, 0.0),
                    SurfaceElevationZM: medium is "SurfaceWater" or "Underwater" ? _world.SurfaceZ : null,
                    HydrostaticPressureKPa: medium is "SurfaceWater" or "Underwater"
                        ? 101.325 + Math.Max(0.0, _world.SurfaceZ - st.Position.Z) * _world.WaterDensityKgM3 * g * 1e-3
                        : null,
                    SubmersionFraction: submersionFraction,
                    TerrainSlopeDeg: null,
                    TerrainFrictionMu: null),
                SensorFaults: CaptureSensorFaultTelemetrySnapshot());
        }
    }
}

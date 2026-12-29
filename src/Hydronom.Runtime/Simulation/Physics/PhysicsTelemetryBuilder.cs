using System;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Runtime.Simulation.Physics;

/// <summary>
/// Builds strictly typed, versioned <see cref="PhysicsTelemetryV1"/> records from real computed
/// 6-DoF marine, ground, VTOL, and sailboat dynamics breakdowns (P2).
/// Placed in <c>Hydronom.Runtime</c> so <c>Hydronom.Simulation</c> retains its pure dependency boundary.
/// </summary>
public static class PhysicsTelemetryBuilder
{
    private static readonly string[] DefaultUnmodeledLosses =
    {
        "battery_internal_resistance_i2r",
        "esc_switching_thermal_loss",
        "propeller_cavitation_and_hull_fouling"
    };

    private static Vec3ContractV1 V(Vec3 v) => new(v.X, v.Y, v.Z);

    public static PhysicsTelemetryV1 FromMarine(
        double simTimeSec,
        long tickIndex,
        string vehicleId,
        string profileId,
        string medium,
        RigidBody6DofState state,
        RigidBody6DofParameters bodyParams,
        Wrench6Dof actuatorWrenchWorld,
        MarineDynamicsBreakdown marine,
        Vec3 waterCurrentWorldMps,
        Vec3 windWorldMps,
        double surfaceElevationZM,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2,
        SensorFaultTelemetrySnapshotV1? sensorFaults = null)
    {
        var totalForce = marine.TotalWrench.ForceWorldN + actuatorWrenchWorld.ForceWorldN;
        var totalTorque = marine.TotalWrench.TorqueBodyNm + actuatorWrenchWorld.TorqueBodyNm;
        double mechPowerW = Math.Abs(Vec3.Dot(actuatorWrenchWorld.ForceWorldN, state.LinearVelocityWorldMps)) +
                            Math.Abs(Vec3.Dot(actuatorWrenchWorld.TorqueBodyNm, state.AngularVelocityBodyRadPerSec));

        return new PhysicsTelemetryV1(
            SchemaVersion: PhysicsTelemetryV1.CurrentSchemaVersion,
            SimTimeSec: simTimeSec,
            TickIndex: tickIndex,
            VehicleId: vehicleId,
            ProfileId: profileId,
            Medium: medium,
            WorldFrameId: "map",
            BodyFrameId: "base_link",
            ForcesAndMoments: new ForceMomentBreakdownV1(
                GravityForceWorldN: V(marine.GravityForceWorldN),
                BuoyancyForceWorldN: V(marine.BuoyancyForceWorldN),
                ActuatorForceWorldN: V(actuatorWrenchWorld.ForceWorldN),
                HydroAeroDragForceWorldN: V(marine.HydrodynamicDragForceWorldN),
                GroundContactForceWorldN: new Vec3ContractV1(0, 0, 0),
                SailWindForceWorldN: V(marine.WindageForceWorldN),
                TotalForceWorldN: V(totalForce),
                ActuatorTorqueBodyNm: V(actuatorWrenchWorld.TorqueBodyNm),
                RestoringTorqueBodyNm: V(marine.HydrostaticRestoringTorqueBodyNm),
                DampingTorqueBodyNm: V(marine.HydrodynamicDragTorqueBodyNm),
                TotalTorqueBodyNm: V(totalTorque)),
            EnergyAndLosses: new EnergyLossBreakdownV1(
                HydroAeroDragLossW: marine.DragPowerLossW,
                RollingResistanceLossW: 0.0,
                ActuatorMechanicalPowerW: mechPowerW,
                TranslationalKineticEnergyJ: state.TranslationalKineticEnergyJ(bodyParams.MassKg),
                RotationalKineticEnergyJ: state.RotationalKineticEnergyJ(bodyParams.InertiaBody),
                GravitationalPotentialEnergyJ: bodyParams.MassKg * gravityMps2 * state.PositionWorldM.Z,
                AllPhysicalLossesModeled: false,
                UnmodeledLossComponents: DefaultUnmodeledLosses),
            Environment: new EnvironmentStateSummaryV1(
                WaterCurrentWorldMps: V(waterCurrentWorldMps),
                WindWorldMps: V(windWorldMps),
                SurfaceElevationZM: surfaceElevationZM,
                HydrostaticPressureKPa: marine.HydrostaticPressureKPa,
                SubmersionFraction: marine.SubmersionFraction,
                TerrainSlopeDeg: null,
                TerrainFrictionMu: null),
            SensorFaults: sensorFaults);
    }

    public static PhysicsTelemetryV1 FromGround(
        double simTimeSec,
        long tickIndex,
        string vehicleId,
        string profileId,
        RigidBody6DofState state,
        RigidBody6DofParameters bodyParams,
        Wrench6Dof commandedActuatorWrenchWorld,
        GroundDynamicsBreakdown ground,
        double gravityMps2 = GravityDynamicsModel.StandardGravityMps2,
        SensorFaultTelemetrySnapshotV1? sensorFaults = null)
    {
        double mechPowerW = Math.Abs(Vec3.Dot(ground.TireTangentialForceWorldN, state.LinearVelocityWorldMps)) +
                            Math.Abs(Vec3.Dot(commandedActuatorWrenchWorld.TorqueBodyNm, state.AngularVelocityBodyRadPerSec));

        return new PhysicsTelemetryV1(
            SchemaVersion: PhysicsTelemetryV1.CurrentSchemaVersion,
            SimTimeSec: simTimeSec,
            TickIndex: tickIndex,
            VehicleId: vehicleId,
            ProfileId: profileId,
            Medium: "Ground",
            WorldFrameId: "map",
            BodyFrameId: "base_link",
            ForcesAndMoments: new ForceMomentBreakdownV1(
                GravityForceWorldN: V(ground.GravityForceWorldN),
                BuoyancyForceWorldN: new Vec3ContractV1(0, 0, 0),
                ActuatorForceWorldN: V(ground.TireTangentialForceWorldN),
                HydroAeroDragForceWorldN: V(ground.AerodynamicDragForceWorldN),
                GroundContactForceWorldN: V(ground.GroundNormalForceWorldN),
                SailWindForceWorldN: new Vec3ContractV1(0, 0, 0),
                TotalForceWorldN: V(ground.TotalWrench.ForceWorldN),
                ActuatorTorqueBodyNm: V(commandedActuatorWrenchWorld.TorqueBodyNm),
                RestoringTorqueBodyNm: new Vec3ContractV1(ground.TotalWrench.TorqueBodyNm.X, ground.TotalWrench.TorqueBodyNm.Y, 0),
                DampingTorqueBodyNm: new Vec3ContractV1(0, 0, ground.TotalWrench.TorqueBodyNm.Z - commandedActuatorWrenchWorld.TorqueBodyNm.Z),
                TotalTorqueBodyNm: V(ground.TotalWrench.TorqueBodyNm)),
            EnergyAndLosses: new EnergyLossBreakdownV1(
                HydroAeroDragLossW: ground.AeroDragPowerLossW,
                RollingResistanceLossW: ground.RollingResistancePowerLossW,
                ActuatorMechanicalPowerW: mechPowerW,
                TranslationalKineticEnergyJ: state.TranslationalKineticEnergyJ(bodyParams.MassKg),
                RotationalKineticEnergyJ: state.RotationalKineticEnergyJ(bodyParams.InertiaBody),
                GravitationalPotentialEnergyJ: bodyParams.MassKg * gravityMps2 * state.PositionWorldM.Z,
                AllPhysicalLossesModeled: false,
                UnmodeledLossComponents: new[] { "battery_internal_resistance_i2r", "drivetrain_gearbox_loss", "tire_thermal_hysteresis" }),
            Environment: new EnvironmentStateSummaryV1(
                WaterCurrentWorldMps: new Vec3ContractV1(0, 0, 0),
                WindWorldMps: new Vec3ContractV1(0, 0, 0),
                SurfaceElevationZM: null,
                HydrostaticPressureKPa: null,
                SubmersionFraction: null,
                TerrainSlopeDeg: ground.SlopeAngleDeg,
                TerrainFrictionMu: ground.FrictionCoefficient),
            SensorFaults: sensorFaults);
    }

    public static PhysicsTelemetryV1 FromVtol(
        double simTimeSec,
        long tickIndex,
        string vehicleId,
        string profileId,
        RigidBody6DofState state,
        RigidBody6DofParameters bodyParams,
        VtolDynamicsEvaluation vtol,
        Vec3 windWorldMps,
        SensorFaultTelemetrySnapshotV1? sensorFaults = null)
    {
        var grav = new Vec3(0.0, 0.0, -bodyParams.MassKg * VtolAerialDynamicsModel.GravityMps2);
        double yawRad = state.Orientation.YawDeg * (Math.PI / 180.0);
        var actForce = new Vec3(vtol.PusherThrustN * Math.Cos(yawRad), vtol.PusherThrustN * Math.Sin(yawRad), vtol.LiftRotorThrustN);
        var totalAeroDrag = vtol.FuselageDragWorldN + vtol.WingDragWorldN;

        return new PhysicsTelemetryV1(
            SchemaVersion: PhysicsTelemetryV1.CurrentSchemaVersion,
            SimTimeSec: simTimeSec,
            TickIndex: tickIndex,
            VehicleId: vehicleId,
            ProfileId: profileId,
            Medium: "Air",
            WorldFrameId: "map",
            BodyFrameId: "base_link",
            ForcesAndMoments: new ForceMomentBreakdownV1(
                GravityForceWorldN: V(grav),
                BuoyancyForceWorldN: new Vec3ContractV1(0, 0, 0),
                ActuatorForceWorldN: V(actForce),
                HydroAeroDragForceWorldN: V(totalAeroDrag),
                GroundContactForceWorldN: new Vec3ContractV1(0, 0, 0),
                SailWindForceWorldN: V(vtol.WingLiftWorldN),
                TotalForceWorldN: V(vtol.WrenchWorld.ForceWorldN),
                ActuatorTorqueBodyNm: V(vtol.WrenchWorld.TorqueBodyNm),
                RestoringTorqueBodyNm: new Vec3ContractV1(0, 0, 0),
                DampingTorqueBodyNm: new Vec3ContractV1(
                    -0.22 * state.AngularVelocityBodyRadPerSec.X,
                    -0.28 * state.AngularVelocityBodyRadPerSec.Y,
                    -0.24 * state.AngularVelocityBodyRadPerSec.Z),
                TotalTorqueBodyNm: V(vtol.WrenchWorld.TorqueBodyNm)),
            EnergyAndLosses: new EnergyLossBreakdownV1(
                HydroAeroDragLossW: vtol.AeroDragPowerLossW,
                RollingResistanceLossW: 0.0,
                ActuatorMechanicalPowerW: vtol.ElectricalPowerW,
                TranslationalKineticEnergyJ: state.TranslationalKineticEnergyJ(bodyParams.MassKg),
                RotationalKineticEnergyJ: state.RotationalKineticEnergyJ(bodyParams.InertiaBody),
                GravitationalPotentialEnergyJ: bodyParams.MassKg * VtolAerialDynamicsModel.GravityMps2 * state.PositionWorldM.Z,
                AllPhysicalLossesModeled: false,
                UnmodeledLossComponents: new[] { "rotor_blade_profile_power", "esc_switching_thermal_loss", "battery_peukert_loss" }),
            Environment: new EnvironmentStateSummaryV1(
                WaterCurrentWorldMps: new Vec3ContractV1(0, 0, 0),
                WindWorldMps: V(windWorldMps),
                SurfaceElevationZM: null,
                HydrostaticPressureKPa: null,
                SubmersionFraction: null,
                TerrainSlopeDeg: null,
                TerrainFrictionMu: null),
            SensorFaults: sensorFaults);
    }

    public static PhysicsTelemetryV1 FromSailboat(
        double simTimeSec,
        long tickIndex,
        string vehicleId,
        string profileId,
        RigidBody6DofState state,
        RigidBody6DofParameters bodyParams,
        SailboatDynamicsEvaluation sail,
        Vec3 trueWindWorldMps,
        Vec3 waterCurrentWorldMps = default,
        SensorFaultTelemetrySnapshotV1? sensorFaults = null)
    {
        double yawRad = state.Orientation.YawDeg * (Math.PI / 180.0);
        double cosY = Math.Cos(yawRad);
        double sinY = Math.Sin(yawRad);
        var sailForceWorld = new Vec3(
            sail.SailDriveForceBodyN * cosY - sail.SailHeelForceBodyN * sinY,
            sail.SailDriveForceBodyN * sinY + sail.SailHeelForceBodyN * cosY,
            0.0);
        var dragForceWorld = new Vec3(
            sail.HullSurgeDragBodyN * cosY - sail.KeelLateralForceBodyN * sinY,
            sail.HullSurgeDragBodyN * sinY + sail.KeelLateralForceBodyN * cosY,
            0.0);

        return new PhysicsTelemetryV1(
            SchemaVersion: PhysicsTelemetryV1.CurrentSchemaVersion,
            SimTimeSec: simTimeSec,
            TickIndex: tickIndex,
            VehicleId: vehicleId,
            ProfileId: profileId,
            Medium: "SurfaceWater",
            WorldFrameId: "map",
            BodyFrameId: "base_link",
            ForcesAndMoments: new ForceMomentBreakdownV1(
                GravityForceWorldN: new Vec3ContractV1(0, 0, -bodyParams.MassKg * SailboatDynamicsModel.GravityMps2),
                BuoyancyForceWorldN: new Vec3ContractV1(0, 0, bodyParams.MassKg * SailboatDynamicsModel.GravityMps2),
                ActuatorForceWorldN: new Vec3ContractV1(0, 0, 0),
                HydroAeroDragForceWorldN: V(dragForceWorld),
                GroundContactForceWorldN: new Vec3ContractV1(0, 0, 0),
                SailWindForceWorldN: V(sailForceWorld),
                TotalForceWorldN: V(sail.WrenchWorld.ForceWorldN),
                ActuatorTorqueBodyNm: new Vec3ContractV1(0, 0, sail.RudderYawTorqueNm),
                RestoringTorqueBodyNm: new Vec3ContractV1(sail.RollTorqueBodyNm, 0, 0),
                DampingTorqueBodyNm: new Vec3ContractV1(0, 0, -10.0 * state.AngularVelocityBodyRadPerSec.Z),
                TotalTorqueBodyNm: V(sail.WrenchWorld.TorqueBodyNm)),
            EnergyAndLosses: new EnergyLossBreakdownV1(
                HydroAeroDragLossW: sail.HydroDragPowerLossW,
                RollingResistanceLossW: 0.0,
                ActuatorMechanicalPowerW: 0.0,
                TranslationalKineticEnergyJ: state.TranslationalKineticEnergyJ(bodyParams.MassKg),
                RotationalKineticEnergyJ: state.RotationalKineticEnergyJ(bodyParams.InertiaBody),
                GravitationalPotentialEnergyJ: 0.0,
                AllPhysicalLossesModeled: false,
                UnmodeledLossComponents: new[] { "wave_making_resistance", "sail_winch_servo_losses", "hull_biofouling" }),
            Environment: new EnvironmentStateSummaryV1(
                WaterCurrentWorldMps: V(waterCurrentWorldMps),
                WindWorldMps: V(trueWindWorldMps),
                SurfaceElevationZM: 0.0,
                HydrostaticPressureKPa: MarineHydrodynamicsModel.StandardAtmosphericPressureKPa,
                SubmersionFraction: 0.5,
                TerrainSlopeDeg: null,
                TerrainFrictionMu: null),
            SensorFaults: sensorFaults);
    }
}

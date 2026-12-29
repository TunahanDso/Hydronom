using System;
using System.Collections.Generic;

namespace Hydronom.Contracts;

/// <summary>
/// Versioned 3D vector DTO (SI units) for physics telemetry contracts.
/// </summary>
public readonly record struct Vec3ContractV1(double X, double Y, double Z);

/// <summary>
/// Decomposed physical forces (world ENU, Newtons) and moments (body FLU, Newton-meters).
/// </summary>
public sealed record ForceMomentBreakdownV1(
    Vec3ContractV1 GravityForceWorldN,
    Vec3ContractV1 BuoyancyForceWorldN,
    Vec3ContractV1 ActuatorForceWorldN,
    Vec3ContractV1 HydroAeroDragForceWorldN,
    Vec3ContractV1 GroundContactForceWorldN,
    Vec3ContractV1 SailWindForceWorldN,
    Vec3ContractV1 TotalForceWorldN,
    Vec3ContractV1 ActuatorTorqueBodyNm,
    Vec3ContractV1 RestoringTorqueBodyNm,
    Vec3ContractV1 DampingTorqueBodyNm,
    Vec3ContractV1 TotalTorqueBodyNm);

/// <summary>
/// Physical mechanical energy and dissipative power loss breakdown [Watts / Joules].
/// Unmodeled loss mechanisms are explicitly enumerated rather than silently assumed zero.
/// </summary>
public sealed record EnergyLossBreakdownV1(
    double HydroAeroDragLossW,
    double RollingResistanceLossW,
    double ActuatorMechanicalPowerW,
    double TranslationalKineticEnergyJ,
    double RotationalKineticEnergyJ,
    double GravitationalPotentialEnergyJ,
    bool AllPhysicalLossesModeled,
    IReadOnlyList<string> UnmodeledLossComponents);

/// <summary>
/// Local physical environment state sampled at the vehicle position and simulation time.
/// </summary>
public sealed record EnvironmentStateSummaryV1(
    Vec3ContractV1 WaterCurrentWorldMps,
    Vec3ContractV1 WindWorldMps,
    double? SurfaceElevationZM,
    double? HydrostaticPressureKPa,
    double? SubmersionFraction,
    double? TerrainSlopeDeg,
    double? TerrainFrictionMu);

/// <summary>
/// Versioned (v1) simulation physics, energy-loss, environment, and sensor-fault telemetry contract (P2).
/// Strictly separated from autonomy decision state so Simulation owns physical truth reporting cleanly.
/// </summary>
public sealed record PhysicsTelemetryV1(
    string SchemaVersion,
    double SimTimeSec,
    long TickIndex,
    string VehicleId,
    string ProfileId,
    string Medium,
    string WorldFrameId,
    string BodyFrameId,
    ForceMomentBreakdownV1 ForcesAndMoments,
    EnergyLossBreakdownV1 EnergyAndLosses,
    EnvironmentStateSummaryV1 Environment,
    SensorFaultTelemetrySnapshotV1? SensorFaults = null)
{
    public const string CurrentSchemaVersion = "hydronom.physics_telemetry.v1";
}

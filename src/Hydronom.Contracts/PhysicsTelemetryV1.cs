using System;
using System.Collections.Generic;

namespace Hydronom.Contracts;

/// <summary>
/// Epistemic provenance classification for every physical telemetry quantity.
/// Uncomputed or domain-inapplicable fields are explicitly classified rather than filled with fake zeros.
/// </summary>
public enum TelemetryValueKindV1
{
    Measured = 0,
    Computed = 1,
    Estimated = 2,
    Unavailable = 3,
    NotApplicable = 4
}

/// <summary>
/// Explicit provenance, unit, source, and uncertainty metadata for a physics telemetry field.
/// </summary>
public sealed record TelemetryFieldProvenanceV1(
    string FieldName,
    TelemetryValueKindV1 Kind,
    string Unit,
    string Source,
    double? Uncertainty = null);

/// <summary>
/// Integrator-level diagnostic summary separating instantaneous initial derivative from
/// step-weighted (e.g. RK4/RK2) force and moment values actually applied across the time step.
/// </summary>
public sealed record IntegratorTelemetrySummaryV1(
    string Method,
    double DeltaTimeSec,
    int SubStepCount,
    Vec3ContractV1 InstantaneousInitialForceWorldN,
    Vec3ContractV1 StepWeightedForceWorldN,
    Vec3ContractV1 InstantaneousInitialTorqueBodyNm,
    Vec3ContractV1 StepWeightedTorqueBodyNm,
    string AggregationSemantics);

/// <summary>
/// Versioned 3D vector DTO (SI units) for physics telemetry contracts.
/// </summary>
public readonly record struct Vec3ContractV1(double X, double Y, double Z);

/// <summary>
/// Decomposed physical forces (world ENU, Newtons) and moments (body FLU, Newton-meters).
/// Extended backward-compatibly with optional domain-specific force components and per-field
/// <see cref="TelemetryValueKindV1"/> provenance so inapplicable components are never confused with physical zeros.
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
    Vec3ContractV1 TotalTorqueBodyNm,
    Vec3ContractV1? RudderForceWorldN = null,
    Vec3ContractV1? LiftForceWorldN = null,
    Vec3ContractV1? GroundReactionForceWorldN = null,
    Vec3ContractV1? TractionForceWorldN = null,
    Vec3ContractV1? RollingResistanceForceWorldN = null,
    Vec3ContractV1? EnvironmentalDisturbanceForceWorldN = null,
    IReadOnlyDictionary<string, TelemetryValueKindV1>? ComponentKinds = null);

/// <summary>
/// Physical mechanical energy and dissipative power loss breakdown [Watts / Joules / Watt-hours].
/// Unmodeled loss mechanisms are explicitly enumerated and classified via <see cref="EnergyKinds"/>
/// rather than silently assumed zero.
/// </summary>
public sealed record EnergyLossBreakdownV1(
    double HydroAeroDragLossW,
    double RollingResistanceLossW,
    double ActuatorMechanicalPowerW,
    double TranslationalKineticEnergyJ,
    double RotationalKineticEnergyJ,
    double GravitationalPotentialEnergyJ,
    bool AllPhysicalLossesModeled,
    IReadOnlyList<string> UnmodeledLossComponents,
    double? DragDissipationEnergyJ = null,
    double? RollingResistanceEnergyJ = null,
    double? ActuatorMechanicalWorkJ = null,
    double? PropulsionElectricalEnergyWh = null,
    double? ActuatorEfficiency = null,
    double? BatteryStateOfCharge = null,
    double? AuxiliaryLoadPowerW = null,
    double? ComputingLoadPowerW = null,
    double? LearningEnergyWh = null,
    double? RegenerativeEnergyWh = null,
    IReadOnlyDictionary<string, TelemetryValueKindV1>? EnergyKinds = null);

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
/// Versioned (v1) simulation physics, energy-loss, environment, and sensor-fault telemetry contract (P2/P05).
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
    SensorFaultTelemetrySnapshotV1? SensorFaults = null,
    IntegratorTelemetrySummaryV1? Integrator = null,
    string? PhysicsModelName = null,
    IReadOnlyList<TelemetryFieldProvenanceV1>? FieldProvenance = null)
{
    public const string CurrentSchemaVersion = "hydronom.physics_telemetry.v1";
}

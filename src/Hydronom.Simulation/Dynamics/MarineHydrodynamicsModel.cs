using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Environment;

namespace Hydronom.Simulation.Dynamics;

/// <summary>
/// Realistic 6-DoF marine and underwater hydrodynamic force/torque model using
/// <see cref="VehicleBuoyancyProfile"/>, <see cref="VehicleHydrodynamicProfile"/>, and
/// <see cref="OceanEnvironmentField"/>.
///
/// Forces and moments modeled:
/// 1. Weight (world -Z): F_g = (0, 0, -m · g) [when IncludeGravity = true]
/// 2. Archimedes buoyancy (world +Z): F_b = (0, 0, +ρ · V_disp · f_sub · g)
/// 3. Hydrostatic CoB–CoM restoring torque (body frame): τ_r = (r_CoB - r_CoM) × (Rᵀ · F_b)
/// 4. Hydrodynamic linear + quadratic drag relative to 3D water current + wave orbital velocity
/// 5. Angular linear + quadratic hydrodynamic rotational damping
/// 6. Surface aerodynamic wind drag on exposed hull freeboard (when WindageDragAreaM2 > 0)
///
/// Note: Added-mass inertial & Kirchhoff/Fossen Coriolis/Munk effects are handled natively
/// by <see cref="Integration.RigidBody6DofIntegrator"/> via <see cref="RigidBody6DofParameters.AddedMassBodyKg"/>.
/// </summary>
public sealed record MarineDynamicsBreakdown(
    Wrench6Dof TotalWrench,
    Vec3 GravityForceWorldN,
    Vec3 BuoyancyForceWorldN,
    Vec3 HydrostaticRestoringTorqueBodyNm,
    Vec3 HydrodynamicDragForceWorldN,
    Vec3 HydrodynamicDragTorqueBodyNm,
    Vec3 WindageForceWorldN,
    Vec3 WindageTorqueBodyNm,
    double SubmersionFraction,
    double DepthBelowSurfaceM,
    double HydrostaticPressureKPa,
    double EffectiveDisplacedVolumeM3,
    double DragPowerLossW,
    Vec3 WaveInertialForceWorldN = default);

public sealed class MarineHydrodynamicsModel : IDynamicsModel
{
    public const double StandardAtmosphericPressureKPa = 101.325;

    private readonly VehicleBuoyancyProfile _buoyancy;
    private readonly VehicleHydrodynamicProfile _hydrodynamics;
    private readonly OceanEnvironmentField _environment;
    private readonly double _hullHeightM;
    private readonly bool _includeGravity;
    private readonly bool _useEnvironmentDensity;
    private readonly double _windageDragAreaM2;
    private readonly double _windCenterOfEffortOffsetZM;
    private readonly double _hullCompressibilityPerPa;
    private readonly bool _includeWaveInertialForce;
    private readonly double _waveAddedMassInertiaCoeff;

    public MarineHydrodynamicsModel(
        VehicleBuoyancyProfile buoyancy,
        VehicleHydrodynamicProfile hydrodynamics,
        OceanEnvironmentField? environment = null,
        double hullHeightM = 0.5,
        bool includeGravity = true,
        bool useEnvironmentDensity = false,
        double windageDragAreaM2 = 0.0,
        double windCenterOfEffortOffsetZM = 0.0,
        double hullCompressibilityPerPa = 0.0,
        bool includeWaveInertialForce = false,
        double waveAddedMassInertiaCoeff = 0.5)
    {
        ArgumentNullException.ThrowIfNull(buoyancy);
        ArgumentNullException.ThrowIfNull(hydrodynamics);

        if (!double.IsFinite(hullHeightM) || hullHeightM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(hullHeightM), hullHeightM, "Hull height must be finite and non-negative [m].");

        if (!double.IsFinite(windageDragAreaM2) || windageDragAreaM2 < 0.0)
            throw new ArgumentOutOfRangeException(nameof(windageDragAreaM2), windageDragAreaM2, "Windage drag area (Cd * A) must be finite and non-negative [m^2].");

        if (!double.IsFinite(windCenterOfEffortOffsetZM))
            throw new ArgumentOutOfRangeException(nameof(windCenterOfEffortOffsetZM), windCenterOfEffortOffsetZM, "Wind center of effort Z offset must be finite [m].");

        if (!double.IsFinite(hullCompressibilityPerPa) || hullCompressibilityPerPa < 0.0)
            throw new ArgumentOutOfRangeException(nameof(hullCompressibilityPerPa), hullCompressibilityPerPa, "Hull compressibility must be finite and non-negative [1/Pa].");
        if (!double.IsFinite(waveAddedMassInertiaCoeff) || waveAddedMassInertiaCoeff < 0.0)
            throw new ArgumentOutOfRangeException(nameof(waveAddedMassInertiaCoeff), waveAddedMassInertiaCoeff, "Wave added-mass inertia coefficient must be finite and non-negative.");

        _buoyancy = buoyancy.Sanitized();
        _hydrodynamics = hydrodynamics.Sanitized();
        _environment = environment ?? OceanEnvironmentField.CalmSeawater;
        _hullHeightM = hullHeightM;
        _includeGravity = includeGravity;
        _useEnvironmentDensity = useEnvironmentDensity;
        _windageDragAreaM2 = windageDragAreaM2;
        _windCenterOfEffortOffsetZM = windCenterOfEffortOffsetZM;
        _hullCompressibilityPerPa = hullCompressibilityPerPa;
        _includeWaveInertialForce = includeWaveInertialForce;
        _waveAddedMassInertiaCoeff = waveAddedMassInertiaCoeff;
    }

    public static MarineHydrodynamicsModel FromDigitalTwin(
        VehicleDigitalTwinView digitalTwin,
        OceanEnvironmentField? environment = null,
        double hullHeightM = 0.5,
        bool useEnvironmentDensity = false,
        double windageDragAreaM2 = 0.0,
        double windCenterOfEffortOffsetZM = 0.0)
    {
        ArgumentNullException.ThrowIfNull(digitalTwin);

        return new MarineHydrodynamicsModel(
            buoyancy: digitalTwin.Buoyancy,
            hydrodynamics: digitalTwin.Hydrodynamics,
            environment: environment ?? new OceanEnvironmentField(
                fluidDensityKgM3: digitalTwin.Buoyancy.FluidDensityKgM3 > 0.0
                    ? digitalTwin.Buoyancy.FluidDensityKgM3
                    : OceanEnvironmentField.DefaultSeawaterDensityKgM3),
            hullHeightM: hullHeightM,
            includeGravity: digitalTwin.Simulation.EnableGravity,
            useEnvironmentDensity: useEnvironmentDensity,
            windageDragAreaM2: windageDragAreaM2,
            windCenterOfEffortOffsetZM: windCenterOfEffortOffsetZM);
    }

    public string Name => "MarineHydrodynamics";
    public OceanEnvironmentField Environment => _environment;

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context) =>
        ComputeWrenchDetailed(in context).TotalWrench;

    public MarineDynamicsBreakdown ComputeWrenchDetailed(in DynamicsEvaluationContext context)
    {
        var state = context.State;
        var parameters = context.Parameters;
        double g = _environment.GravityMps2;

        var gravityWorld = Vec3.Zero;
        var buoyancyWorld = Vec3.Zero;
        var restoringTorqueBody = Vec3.Zero;
        var dragForceWorld = Vec3.Zero;
        var dragTorqueBody = Vec3.Zero;
        var windageForceWorld = Vec3.Zero;
        var windageTorqueBody = Vec3.Zero;

        double surfaceZ = _environment.GetSurfaceElevationZ(state.PositionWorldM.X, state.PositionWorldM.Y, context.SimulationTimeSec);
        double depthBelowSurfaceM = Math.Max(0.0, surfaceZ - state.PositionWorldM.Z);
        double submersion = _environment.GetSubmersionFraction(
            state.PositionWorldM,
            _hullHeightM,
            context.SimulationTimeSec);

        double rho = _useEnvironmentDensity
            ? _environment.FluidDensityKgM3
            : (_buoyancy.FluidDensityKgM3 > 0.0 ? _buoyancy.FluidDensityKgM3 : _environment.FluidDensityKgM3);

        double gaugePressurePa = rho * g * depthBelowSurfaceM;
        double hydrostaticPressureKPa = StandardAtmosphericPressureKPa + gaugePressurePa * 1e-3;
        double effectiveVolumeM3 = _buoyancy.DisplacedVolumeM3;

        // 1. Gravity in world -Z
        if (_includeGravity)
        {
            gravityWorld = new Vec3(0.0, 0.0, -parameters.MassKg * g);
        }

        // 2. Archimedes buoyancy (with optional hydrostatic hull compressibility at depth) & CoB-CoM restoring torque
        if (_buoyancy.Enabled && submersion > 0.0 && _buoyancy.DisplacedVolumeM3 > 0.0)
        {
            if (_hullCompressibilityPerPa > 0.0 && gaugePressurePa > 0.0)
            {
                double compressionScale = Math.Clamp(1.0 - _hullCompressibilityPerPa * gaugePressurePa, 0.5, 1.0);
                effectiveVolumeM3 = _buoyancy.DisplacedVolumeM3 * compressionScale;
            }

            double buoyancyForceN = rho * effectiveVolumeM3 * submersion * g;
            buoyancyWorld = new Vec3(0.0, 0.0, buoyancyForceN);

            // Hydrostatic restoring moment about CoM in body frame: τ = (r_CoB - r_CoM) × (Rᵀ · F_buoy)
            var leverArmBody = _buoyancy.CenterOfBuoyancyM - parameters.CenterOfMassBodyM;
            var buoyancyBody = state.Orientation.WorldToBody(buoyancyWorld);
            restoringTorqueBody = Vec3.Cross(leverArmBody, buoyancyBody);
        }

        double dragPowerLossW = 0.0;

        // 3. Hydrodynamic linear + quadratic drag relative to 3D water current + wave orbital velocity
        if (_hydrodynamics.Enabled && submersion > 0.0)
        {
            var waterVelocityWorld = _environment.GetWaterVelocityWorldMps(state.PositionWorldM, context.SimulationTimeSec);
            var relativeVelocityWorld = state.LinearVelocityWorldMps - waterVelocityWorld;
            var vRelBody = state.Orientation.WorldToBody(relativeVelocityWorld);

            var dragForceBody = new Vec3(
                -submersion * (_hydrodynamics.LinearDrag.X * vRelBody.X + _hydrodynamics.QuadraticDrag.X * Math.Abs(vRelBody.X) * vRelBody.X),
                -submersion * (_hydrodynamics.LinearDrag.Y * vRelBody.Y + _hydrodynamics.QuadraticDrag.Y * Math.Abs(vRelBody.Y) * vRelBody.Y),
                -submersion * (_hydrodynamics.LinearDrag.Z * vRelBody.Z + _hydrodynamics.QuadraticDrag.Z * Math.Abs(vRelBody.Z) * vRelBody.Z));

            dragForceWorld = state.Orientation.BodyToWorld(dragForceBody);

            var wb = state.AngularVelocityBodyRadPerSec;
            dragTorqueBody = new Vec3(
                -submersion * (_hydrodynamics.AngularLinearDrag.X * wb.X + _hydrodynamics.AngularQuadraticDrag.X * Math.Abs(wb.X) * wb.X),
                -submersion * (_hydrodynamics.AngularLinearDrag.Y * wb.Y + _hydrodynamics.AngularQuadraticDrag.Y * Math.Abs(wb.Y) * wb.Y),
                -submersion * (_hydrodynamics.AngularLinearDrag.Z * wb.Z + _hydrodynamics.AngularQuadraticDrag.Z * Math.Abs(wb.Z) * wb.Z));

            dragPowerLossW += Math.Max(0.0, -Vec3.Dot(dragForceBody, vRelBody) - Vec3.Dot(dragTorqueBody, wb));
        }

        // 3b. Froude-Krylov / Morison wave inertial force: F_FK = rho * (1 + C_a) * V_sub * (du_w / dt)
        var waveInertialForceWorld = Vec3.Zero;
        if (_includeWaveInertialForce && submersion > 0.0 && effectiveVolumeM3 > 0.0)
        {
            var fluidAccelWorld = _environment.GetWaterAccelerationWorldMps2(state.PositionWorldM, context.SimulationTimeSec);
            if (fluidAccelWorld.Length > 0.0)
            {
                double inertialMassKg = rho * (1.0 + _waveAddedMassInertiaCoeff) * effectiveVolumeM3 * submersion;
                waveInertialForceWorld = fluidAccelWorld * inertialMassKg;
            }
        }

        // 4. Aerodynamic surface wind disturbance on exposed hull freeboard
        double exposedFraction = 1.0 - submersion;
        if (_windageDragAreaM2 > 0.0 && exposedFraction > 1e-6)
        {
            var windWorld = _environment.SurfaceWindWorldMps;
            var relWindWorld = windWorld - state.LinearVelocityWorldMps;
            double relWindSpeed = relWindWorld.Length;
            if (relWindSpeed > 1e-9)
            {
                double qDyn = 0.5 * _environment.AirDensityKgM3 * _windageDragAreaM2 * exposedFraction * relWindSpeed;
                windageForceWorld = relWindWorld * qDyn;

                if (Math.Abs(_windCenterOfEffortOffsetZM) > 1e-9)
                {
                    var windArmBody = new Vec3(0.0, 0.0, _windCenterOfEffortOffsetZM) - parameters.CenterOfMassBodyM;
                    var windForceBody = state.Orientation.WorldToBody(windageForceWorld);
                    windageTorqueBody = Vec3.Cross(windArmBody, windForceBody);
                }
            }
        }

        var totalForceWorld = gravityWorld + buoyancyWorld + dragForceWorld + waveInertialForceWorld + windageForceWorld;
        var totalTorqueBody = restoringTorqueBody + dragTorqueBody + windageTorqueBody;

        return new MarineDynamicsBreakdown(
            TotalWrench: new Wrench6Dof(totalForceWorld, totalTorqueBody),
            GravityForceWorldN: gravityWorld,
            BuoyancyForceWorldN: buoyancyWorld,
            HydrostaticRestoringTorqueBodyNm: restoringTorqueBody,
            HydrodynamicDragForceWorldN: dragForceWorld,
            HydrodynamicDragTorqueBodyNm: dragTorqueBody,
            WindageForceWorldN: windageForceWorld,
            WindageTorqueBodyNm: windageTorqueBody,
            SubmersionFraction: submersion,
            DepthBelowSurfaceM: depthBelowSurfaceM,
            HydrostaticPressureKPa: hydrostaticPressureKPa,
            EffectiveDisplacedVolumeM3: effectiveVolumeM3,
            DragPowerLossW: dragPowerLossW,
            WaveInertialForceWorldN: waveInertialForceWorld);
    }
}

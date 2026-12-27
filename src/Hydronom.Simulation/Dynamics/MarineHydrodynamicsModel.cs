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
public sealed class MarineHydrodynamicsModel : IDynamicsModel
{
    private readonly VehicleBuoyancyProfile _buoyancy;
    private readonly VehicleHydrodynamicProfile _hydrodynamics;
    private readonly OceanEnvironmentField _environment;
    private readonly double _hullHeightM;
    private readonly bool _includeGravity;
    private readonly bool _useEnvironmentDensity;
    private readonly double _windageDragAreaM2;
    private readonly double _windCenterOfEffortOffsetZM;

    public MarineHydrodynamicsModel(
        VehicleBuoyancyProfile buoyancy,
        VehicleHydrodynamicProfile hydrodynamics,
        OceanEnvironmentField? environment = null,
        double hullHeightM = 0.5,
        bool includeGravity = true,
        bool useEnvironmentDensity = false,
        double windageDragAreaM2 = 0.0,
        double windCenterOfEffortOffsetZM = 0.0)
    {
        ArgumentNullException.ThrowIfNull(buoyancy);
        ArgumentNullException.ThrowIfNull(hydrodynamics);

        if (!double.IsFinite(hullHeightM) || hullHeightM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(hullHeightM), hullHeightM, "Hull height must be finite and non-negative [m].");

        if (!double.IsFinite(windageDragAreaM2) || windageDragAreaM2 < 0.0)
            throw new ArgumentOutOfRangeException(nameof(windageDragAreaM2), windageDragAreaM2, "Windage drag area (Cd * A) must be finite and non-negative [m^2].");

        if (!double.IsFinite(windCenterOfEffortOffsetZM))
            throw new ArgumentOutOfRangeException(nameof(windCenterOfEffortOffsetZM), windCenterOfEffortOffsetZM, "Wind center of effort Z offset must be finite [m].");

        _buoyancy = buoyancy.Sanitized();
        _hydrodynamics = hydrodynamics.Sanitized();
        _environment = environment ?? OceanEnvironmentField.CalmSeawater;
        _hullHeightM = hullHeightM;
        _includeGravity = includeGravity;
        _useEnvironmentDensity = useEnvironmentDensity;
        _windageDragAreaM2 = windageDragAreaM2;
        _windCenterOfEffortOffsetZM = windCenterOfEffortOffsetZM;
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

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
    {
        var state = context.State;
        var parameters = context.Parameters;
        double g = _environment.GravityMps2;

        var totalForceWorld = Vec3.Zero;
        var totalTorqueBody = Vec3.Zero;

        double submersion = _environment.GetSubmersionFraction(
            state.PositionWorldM,
            _hullHeightM,
            context.SimulationTimeSec);

        // 1. Gravity in world -Z
        if (_includeGravity)
        {
            totalForceWorld += new Vec3(0.0, 0.0, -parameters.MassKg * g);
        }

        // 2. Archimedes buoyancy & CoB-CoM hydrostatic restoring torque
        if (_buoyancy.Enabled && submersion > 0.0 && _buoyancy.DisplacedVolumeM3 > 0.0)
        {
            double rho = _useEnvironmentDensity
                ? _environment.FluidDensityKgM3
                : (_buoyancy.FluidDensityKgM3 > 0.0 ? _buoyancy.FluidDensityKgM3 : _environment.FluidDensityKgM3);

            double buoyancyForceN = rho * _buoyancy.DisplacedVolumeM3 * submersion * g;
            var buoyancyWorld = new Vec3(0.0, 0.0, buoyancyForceN);
            totalForceWorld += buoyancyWorld;

            // Hydrostatic restoring moment about CoM in body frame: τ = (r_CoB - r_CoM) × (Rᵀ · F_buoy)
            var leverArmBody = _buoyancy.CenterOfBuoyancyM - parameters.CenterOfMassBodyM;
            var buoyancyBody = state.Orientation.WorldToBody(buoyancyWorld);
            totalTorqueBody += Vec3.Cross(leverArmBody, buoyancyBody);
        }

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

            totalForceWorld += state.Orientation.BodyToWorld(dragForceBody);

            var wb = state.AngularVelocityBodyRadPerSec;
            var dragTorqueBody = new Vec3(
                -submersion * (_hydrodynamics.AngularLinearDrag.X * wb.X + _hydrodynamics.AngularQuadraticDrag.X * Math.Abs(wb.X) * wb.X),
                -submersion * (_hydrodynamics.AngularLinearDrag.Y * wb.Y + _hydrodynamics.AngularQuadraticDrag.Y * Math.Abs(wb.Y) * wb.Y),
                -submersion * (_hydrodynamics.AngularLinearDrag.Z * wb.Z + _hydrodynamics.AngularQuadraticDrag.Z * Math.Abs(wb.Z) * wb.Z));

            totalTorqueBody += dragTorqueBody;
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
                var windForceWorld = relWindWorld * qDyn;
                totalForceWorld += windForceWorld;

                if (Math.Abs(_windCenterOfEffortOffsetZM) > 1e-9)
                {
                    var windArmBody = new Vec3(0.0, 0.0, _windCenterOfEffortOffsetZM) - parameters.CenterOfMassBodyM;
                    var windForceBody = state.Orientation.WorldToBody(windForceWorld);
                    totalTorqueBody += Vec3.Cross(windArmBody, windForceBody);
                }
            }
        }

        return new Wrench6Dof(totalForceWorld, totalTorqueBody);
    }
}

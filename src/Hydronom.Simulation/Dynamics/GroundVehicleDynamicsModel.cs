using System;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Environment;

namespace Hydronom.Simulation.Dynamics;

public enum GroundVehicleDriveMode
{
    /// <summary>Skid-steer / differential drive (ARAZI default): can pivot in place subject to tire friction.</summary>
    DifferentialDrive = 0,

    /// <summary>Ackermann front-steered vehicle with strict minimum turning radius R_min = wheelbase / tan(maxSteer).</summary>
    Ackermann = 1
}

/// <summary>
/// Physical parameters for the 6-DoF terrain-coupled UGV dynamics model (HYD-F06-03).
/// </summary>
public sealed record GroundVehicleDynamicsParameters(
    GroundVehicleDriveMode DriveMode = GroundVehicleDriveMode.DifferentialDrive,
    double ChassisClearanceToCoMM = 0.25,
    double TrackWidthM = 0.65,
    double WheelbaseM = 0.85,
    double MinTurningRadiusM = 1.80,
    double ContactStiffnessNPerM = 18_000.0,
    double ContactDampingNsPerM = 1_800.0,
    double LateralTireStiffnessNPerMps = 450.0,
    double AttitudeAlignmentStiffnessNmPerRad = 120.0,
    double AttitudeAlignmentDampingNmsPerRad = 35.0,
    double YawDampingNmsPerRad = 18.0,
    double AerodynamicDragAreaM2 = 0.45,
    double AirDensityKgM3 = OceanEnvironmentField.DefaultAirDensityKgM3,
    double GravityMps2 = GravityDynamicsModel.StandardGravityMps2,
    double VelocitySmoothingMps = 0.05)
{
    public void Validate()
    {
        if (!double.IsFinite(ChassisClearanceToCoMM) || ChassisClearanceToCoMM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(ChassisClearanceToCoMM), "ChassisClearanceToCoMM must be finite and positive [m].");
        if (!double.IsFinite(TrackWidthM) || TrackWidthM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(TrackWidthM), "TrackWidthM must be finite and positive [m].");
        if (!double.IsFinite(WheelbaseM) || WheelbaseM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(WheelbaseM), "WheelbaseM must be finite and positive [m].");
        if (!double.IsFinite(MinTurningRadiusM) || MinTurningRadiusM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MinTurningRadiusM), "MinTurningRadiusM must be finite and positive [m].");
        if (!double.IsFinite(ContactStiffnessNPerM) || ContactStiffnessNPerM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(ContactStiffnessNPerM), "ContactStiffnessNPerM must be finite and positive.");
        if (!double.IsFinite(ContactDampingNsPerM) || ContactDampingNsPerM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(ContactDampingNsPerM), "ContactDampingNsPerM must be finite and non-negative.");
        if (!double.IsFinite(LateralTireStiffnessNPerMps) || LateralTireStiffnessNPerMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(LateralTireStiffnessNPerMps), "LateralTireStiffnessNPerMps must be finite and non-negative.");
        if (!double.IsFinite(AttitudeAlignmentStiffnessNmPerRad) || AttitudeAlignmentStiffnessNmPerRad < 0.0)
            throw new ArgumentOutOfRangeException(nameof(AttitudeAlignmentStiffnessNmPerRad), "AttitudeAlignmentStiffnessNmPerRad must be finite and non-negative.");
        if (!double.IsFinite(AttitudeAlignmentDampingNmsPerRad) || AttitudeAlignmentDampingNmsPerRad < 0.0)
            throw new ArgumentOutOfRangeException(nameof(AttitudeAlignmentDampingNmsPerRad), "AttitudeAlignmentDampingNmsPerRad must be finite and non-negative.");
        if (!double.IsFinite(YawDampingNmsPerRad) || YawDampingNmsPerRad < 0.0)
            throw new ArgumentOutOfRangeException(nameof(YawDampingNmsPerRad), "YawDampingNmsPerRad must be finite and non-negative.");
        if (!double.IsFinite(AerodynamicDragAreaM2) || AerodynamicDragAreaM2 < 0.0)
            throw new ArgumentOutOfRangeException(nameof(AerodynamicDragAreaM2), "AerodynamicDragAreaM2 must be finite and non-negative.");
        if (!double.IsFinite(AirDensityKgM3) || AirDensityKgM3 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(AirDensityKgM3), "AirDensityKgM3 must be finite and positive.");
        if (!double.IsFinite(GravityMps2) || GravityMps2 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(GravityMps2), "GravityMps2 must be finite and positive.");
        if (!double.IsFinite(VelocitySmoothingMps) || VelocitySmoothingMps <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(VelocitySmoothingMps), "VelocitySmoothingMps must be finite and positive.");
    }
}

/// <summary>
/// Terrain-coupled 6-DoF Unmanned Ground Vehicle (UGV — ARAZİ) dynamics model (HYD-F06-03).
///
/// Models:
/// - Gravity in world -Z
/// - Non-penetrating penalty spring-damper terrain contact along exact surface normal n(x, y)
/// - Surface-aligned pitch/roll suspension restoring torque
/// - Tire friction cone clamp: |F_tangent| <= mu * F_normal (prevents unphysical climb on steep slopes)
/// - Rolling resistance opposing longitudinal motion
/// - Lateral cornering grip opposing body-Y slip
/// - Differential-drive or Ackermann minimum turning-radius yaw constraint
/// - Aerodynamic drag
///
/// Note: Attach this model with <see cref="CompositeDynamicsModel"/> using
/// <c>includeExternalControlWrench: false</c> (or pass directly to <see cref="Integration.RigidBody6DofIntegrator"/>),
/// because this model consumes and friction-clamps <see cref="DynamicsEvaluationContext.ExternalControlWrench"/>
/// against available ground normal load F_n.
/// </summary>
public sealed record GroundDynamicsBreakdown(
    Wrench6Dof TotalWrench,
    Vec3 GravityForceWorldN,
    Vec3 GroundNormalForceWorldN,
    Vec3 TireTangentialForceWorldN,
    Vec3 AerodynamicDragForceWorldN,
    double NormalForceN,
    double FrictionConeLimitN,
    double LongitudinalTireForceN,
    double LateralTireForceN,
    double RollingResistanceForceN,
    double SlopeAngleDeg,
    double FrictionCoefficient,
    bool FrictionConeSaturated,
    double RollingResistancePowerLossW,
    double AeroDragPowerLossW,
    Vec3 RollingResistanceForceWorldN = default);

public sealed class GroundVehicleDynamicsModel : IDynamicsModel
{
    private readonly ITerrainHeightField _terrain;
    private readonly GroundVehicleDynamicsParameters _params;

    public GroundVehicleDynamicsModel(
        ITerrainHeightField? terrain = null,
        GroundVehicleDynamicsParameters? parameters = null)
    {
        _terrain = terrain ?? FlatTerrainHeightField.CompactedDirt;
        _params = parameters ?? new GroundVehicleDynamicsParameters();
        _params.Validate();
    }

    public string Name => "GroundVehicleDynamics";
    public ITerrainHeightField Terrain => _terrain;
    public GroundVehicleDynamicsParameters Parameters => _params;

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context) =>
        ComputeWrenchDetailed(in context).TotalWrench;

    public GroundDynamicsBreakdown ComputeWrenchDetailed(in DynamicsEvaluationContext context)
    {
        var state = context.State;
        var massKg = context.Parameters.MassKg;
        var sample = _terrain.Sample(state.PositionWorldM.X, state.PositionWorldM.Y);

        var gravityWorld = new Vec3(0.0, 0.0, -massKg * _params.GravityMps2);
        var normalForceWorld = Vec3.Zero;
        var tireForceWorld = Vec3.Zero;
        var aeroDragWorld = Vec3.Zero;
        var totalTorqueBody = Vec3.Zero;

        // Distance of vehicle lowest contact point below terrain surface (positive = in contact)
        double expectedCoMHeightM = sample.HeightM + _params.ChassisClearanceToCoMM * sample.NormalWorld.Z;
        double penetrationM = (expectedCoMHeightM - state.PositionWorldM.Z) * sample.NormalWorld.Z;
        double vNormalMps = Vec3.Dot(state.LinearVelocityWorldMps, sample.NormalWorld);

        double normalForceN = 0.0;
        if (penetrationM > 0.0)
        {
            normalForceN = Math.Max(0.0, _params.ContactStiffnessNPerM * penetrationM - _params.ContactDampingNsPerM * vNormalMps);
            normalForceWorld = sample.NormalWorld * normalForceN;
        }

        double maxFrictionN = sample.FrictionCoefficient * normalForceN;
        double desiredLongN = 0.0;
        double desiredLatN = 0.0;
        double rollingResistN = 0.0;
        bool frictionConeSaturated = false;
        double rollingPowerLossW = 0.0;
        var rollingResistWorld = Vec3.Zero;

        if (normalForceN > 0.0)
        {
            // Project body forward axis onto the local terrain tangent plane
            var bodyForwardWorld = state.Orientation.BodyToWorld(new Vec3(1.0, 0.0, 0.0));
            var tangentForward = bodyForwardWorld - sample.NormalWorld * Vec3.Dot(bodyForwardWorld, sample.NormalWorld);
            double tfLen = tangentForward.Length;
            tangentForward = tfLen > 1e-9 ? tangentForward / tfLen : new Vec3(1.0, 0.0, 0.0);

            var tangentLeft = Vec3.Cross(sample.NormalWorld, tangentForward);
            double tlLen = tangentLeft.Length;
            tangentLeft = tlLen > 1e-9 ? tangentLeft / tlLen : new Vec3(0.0, 1.0, 0.0);

            double vLongMps = Vec3.Dot(state.LinearVelocityWorldMps, tangentForward);
            double vLatMps = Vec3.Dot(state.LinearVelocityWorldMps, tangentLeft);

            // External drive/brake force from control wrench in body frame
            var cmdForceBody = state.Orientation.WorldToBody(context.ExternalControlWrench.ForceWorldN);
            var cmdTorqueBody = context.ExternalControlWrench.TorqueBodyNm;

            // Longitudinal force: commanded propulsion/braking + rolling resistance + continuous slope static friction
            rollingResistN = -sample.RollingResistanceCoefficient * normalForceN * Math.Tanh(vLongMps / _params.VelocitySmoothingMps);

            double gravityAlongForwardN = Vec3.Dot(gravityWorld, tangentForward);
            desiredLongN = cmdForceBody.X + rollingResistN;

            bool nearRestOnSlope = Math.Abs(vLongMps) < _params.VelocitySmoothingMps && Math.Abs(gravityAlongForwardN) > 1e-6;
            bool cmdInsufficientToMoveUphill =
                Math.Sign(cmdForceBody.X) != Math.Sign(gravityAlongForwardN) &&
                Math.Abs(cmdForceBody.X) < Math.Abs(gravityAlongForwardN);

            if ((Math.Abs(cmdForceBody.X) < 1e-9 && Math.Abs(gravityAlongForwardN) > 1e-6) ||
                (nearRestOnSlope && cmdInsufficientToMoveUphill))
            {
                if (Math.Abs(gravityAlongForwardN) <= maxFrictionN)
                {
                    // Within static friction cone (tan(slope) <= mu): tire static grip holds continuously against slope gravity
                    double staticDampingN = -Math.Min(maxFrictionN, 400.0 * Math.Abs(vLongMps)) * Math.Sign(vLongMps);
                    desiredLongN = Math.Clamp(-gravityAlongForwardN + staticDampingN, -maxFrictionN, maxFrictionN);
                }
                else
                {
                    // Slope exceeds friction cone (tan(slope) > mu): tires break traction -> kinetic Coulomb friction opposes slip
                    double kineticFrictionN = -0.85 * maxFrictionN * Math.Tanh(vLongMps / _params.VelocitySmoothingMps);
                    desiredLongN = Math.Clamp(kineticFrictionN + rollingResistN, -maxFrictionN, maxFrictionN);
                }
            }

            // Lateral cornering grip opposes side-slip
            desiredLatN = -_params.LateralTireStiffnessNPerMps * vLatMps;

            // Enforce circular Coulomb friction cone: sqrt(Fx^2 + Fy^2) <= mu * Fn
            double totalTangentialMag = Math.Sqrt(desiredLongN * desiredLongN + desiredLatN * desiredLatN);
            if (totalTangentialMag > maxFrictionN && totalTangentialMag > 1e-12)
            {
                double scale = maxFrictionN / totalTangentialMag;
                desiredLongN *= scale;
                desiredLatN *= scale;
                frictionConeSaturated = true;
            }

            tireForceWorld = tangentForward * desiredLongN + tangentLeft * desiredLatN;
            rollingResistWorld = tangentForward * rollingResistN;
            rollingPowerLossW = Math.Max(0.0, -rollingResistN * vLongMps);

            // Yaw actuation: bounded by tire traction lever arm AND (in Ackermann mode) minimum turning radius
            double maxYawTorqueFrictionNm = maxFrictionN * (_params.TrackWidthM * 0.5);
            double yawTorqueNm = Math.Clamp(cmdTorqueBody.Z, -maxYawTorqueFrictionNm, maxYawTorqueFrictionNm);

            double wz = state.AngularVelocityBodyRadPerSec.Z;
            if (_params.DriveMode == GroundVehicleDriveMode.Ackermann)
            {
                double maxYawRateRadPerSec = Math.Abs(vLongMps) / _params.MinTurningRadiusM;
                if (Math.Abs(vLongMps) < 0.02)
                {
                    yawTorqueNm = 0.0;
                }

                if (Math.Abs(wz) > maxYawRateRadPerSec)
                {
                    double excess = wz - Math.Sign(wz) * maxYawRateRadPerSec;
                    yawTorqueNm -= excess * 80.0;
                }
                else if (Math.Abs(wz) > 0.9 * maxYawRateRadPerSec && Math.Sign(yawTorqueNm) == Math.Sign(wz))
                {
                    yawTorqueNm *= 0.2;
                }
            }

            yawTorqueNm -= _params.YawDampingNmsPerRad * wz;

            // Align body +Z axis with terrain surface normal (suspension pitch/roll spring-damper)
            var bodyUpWorld = state.Orientation.BodyToWorld(new Vec3(0.0, 0.0, 1.0));
            var alignErrorWorld = Vec3.Cross(bodyUpWorld, sample.NormalWorld);
            var alignErrorBody = state.Orientation.WorldToBody(alignErrorWorld);
            var wb = state.AngularVelocityBodyRadPerSec;

            double tx = _params.AttitudeAlignmentStiffnessNmPerRad * alignErrorBody.X - _params.AttitudeAlignmentDampingNmsPerRad * wb.X;
            double ty = _params.AttitudeAlignmentStiffnessNmPerRad * alignErrorBody.Y - _params.AttitudeAlignmentDampingNmsPerRad * wb.Y;

            totalTorqueBody += new Vec3(tx, ty, yawTorqueNm);
        }

        // Aerodynamic drag: F_aero = -0.5 * rho * CdA * |v| * v
        double aeroPowerLossW = 0.0;
        if (_params.AerodynamicDragAreaM2 > 0.0)
        {
            var v = state.LinearVelocityWorldMps;
            double speed = v.Length;
            if (speed > 1e-12)
            {
                double aeroCoeff = 0.5 * _params.AirDensityKgM3 * _params.AerodynamicDragAreaM2 * speed;
                aeroDragWorld = v * (-aeroCoeff);
                aeroPowerLossW = Math.Max(0.0, -Vec3.Dot(aeroDragWorld, v));
            }
        }

        var totalForceWorld = gravityWorld + normalForceWorld + tireForceWorld + aeroDragWorld;
        return new GroundDynamicsBreakdown(
            TotalWrench: new Wrench6Dof(totalForceWorld, totalTorqueBody),
            GravityForceWorldN: gravityWorld,
            GroundNormalForceWorldN: normalForceWorld,
            TireTangentialForceWorldN: tireForceWorld,
            AerodynamicDragForceWorldN: aeroDragWorld,
            NormalForceN: normalForceN,
            FrictionConeLimitN: maxFrictionN,
            LongitudinalTireForceN: desiredLongN,
            LateralTireForceN: desiredLatN,
            RollingResistanceForceN: rollingResistN,
            SlopeAngleDeg: sample.SlopeRad * (180.0 / Math.PI),
            FrictionCoefficient: sample.FrictionCoefficient,
            FrictionConeSaturated: frictionConeSaturated,
            RollingResistancePowerLossW: rollingPowerLossW,
            AeroDragPowerLossW: aeroPowerLossW,
            RollingResistanceForceWorldN: rollingResistWorld);
    }
}

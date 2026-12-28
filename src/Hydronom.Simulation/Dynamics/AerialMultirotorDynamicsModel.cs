using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Environment;

namespace Hydronom.Simulation.Dynamics;

/// <summary>
/// Geometry and aerodynamic thrust/torque spec for a single multirotor propulsion unit.
/// </summary>
public readonly record struct MultirotorRotorSpec(
    string RotorId,
    Vec3 PositionBodyM,
    Vec3 ThrustAxisBody,
    double MaxThrustN,
    double YawTorquePerNewtonM,
    int SpinDirection) // +1 CW, -1 CCW
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RotorId))
            throw new ArgumentException("RotorId is required.", nameof(RotorId));
        if (!IsFinite(PositionBodyM))
            throw new ArgumentException($"Rotor '{RotorId}' PositionBodyM must be finite.", nameof(PositionBodyM));
        if (!IsFinite(ThrustAxisBody) || ThrustAxisBody.Length <= 1e-9)
            throw new ArgumentException($"Rotor '{RotorId}' ThrustAxisBody must be finite and non-zero.", nameof(ThrustAxisBody));
        if (!double.IsFinite(MaxThrustN) || MaxThrustN <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxThrustN), $"Rotor '{RotorId}' MaxThrustN must be finite and positive.");
        if (!double.IsFinite(YawTorquePerNewtonM) || YawTorquePerNewtonM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(YawTorquePerNewtonM), $"Rotor '{RotorId}' YawTorquePerNewtonM must be finite and non-negative.");
        if (SpinDirection != 1 && SpinDirection != -1)
            throw new ArgumentOutOfRangeException(nameof(SpinDirection), $"Rotor '{RotorId}' SpinDirection must be +1 or -1.");
    }

    public Vec3 UnitThrustAxis => ThrustAxisBody / ThrustAxisBody.Length;

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

/// <summary>
/// Physical parameters for the 6-DoF multirotor aerial vehicle (UAV) dynamics model (HYD-F06-03).
/// </summary>
public sealed record AerialMultirotorParameters(
    Vec3 LinearAerodynamicDragNsPerM,
    Vec3 QuadraticDragAreaM2,
    Vec3 AngularDragNmsPerRad,
    double AirDensityKgM3 = OceanEnvironmentField.DefaultAirDensityKgM3,
    double GravityMps2 = GravityDynamicsModel.StandardGravityMps2,
    Vec3 WindVelocityWorldMps = default,
    bool EnableGroundContact = true,
    double GroundElevationZM = 0.0,
    double GroundContactStiffnessNPerM = 8_000.0,
    double GroundContactDampingNsPerM = 400.0)
{
    public static AerialMultirotorParameters DefaultQuadrotor { get; } = new(
        LinearAerodynamicDragNsPerM: new Vec3(0.18, 0.18, 0.25),
        QuadraticDragAreaM2: new Vec3(0.14, 0.14, 0.22),
        AngularDragNmsPerRad: new Vec3(0.06, 0.06, 0.08));

    public void Validate()
    {
        if (!IsNonNegativeFinite(LinearAerodynamicDragNsPerM))
            throw new ArgumentOutOfRangeException(nameof(LinearAerodynamicDragNsPerM), "LinearAerodynamicDragNsPerM must be finite and non-negative.");
        if (!IsNonNegativeFinite(QuadraticDragAreaM2))
            throw new ArgumentOutOfRangeException(nameof(QuadraticDragAreaM2), "QuadraticDragAreaM2 must be finite and non-negative.");
        if (!IsNonNegativeFinite(AngularDragNmsPerRad))
            throw new ArgumentOutOfRangeException(nameof(AngularDragNmsPerRad), "AngularDragNmsPerRad must be finite and non-negative.");
        if (!double.IsFinite(AirDensityKgM3) || AirDensityKgM3 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(AirDensityKgM3), "AirDensityKgM3 must be finite and positive.");
        if (!double.IsFinite(GravityMps2) || GravityMps2 <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(GravityMps2), "GravityMps2 must be finite and positive.");
        if (!double.IsFinite(WindVelocityWorldMps.X) || !double.IsFinite(WindVelocityWorldMps.Y) || !double.IsFinite(WindVelocityWorldMps.Z))
            throw new ArgumentException("WindVelocityWorldMps must be finite.", nameof(WindVelocityWorldMps));
        if (!double.IsFinite(GroundElevationZM))
            throw new ArgumentOutOfRangeException(nameof(GroundElevationZM), "GroundElevationZM must be finite.");
        if (!double.IsFinite(GroundContactStiffnessNPerM) || GroundContactStiffnessNPerM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(GroundContactStiffnessNPerM), "GroundContactStiffnessNPerM must be finite and positive.");
        if (!double.IsFinite(GroundContactDampingNsPerM) || GroundContactDampingNsPerM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(GroundContactDampingNsPerM), "GroundContactDampingNsPerM must be finite and non-negative.");
    }

    private static bool IsNonNegativeFinite(Vec3 v) =>
        double.IsFinite(v.X) && v.X >= 0.0 &&
        double.IsFinite(v.Y) && v.Y >= 0.0 &&
        double.IsFinite(v.Z) && v.Z >= 0.0;
}

/// <summary>
/// 6-DoF Multirotor Aerial Vehicle (UAV) dynamics model (HYD-F06-03).
///
/// Models:
/// - Exact weight in world -Z: F_g = (0, 0, -m * g)
/// - Multirotor propulsion wrench from per-rotor thrust inputs (or clamped external body wrench)
/// - Exact hover balance at T = m * g (zero vertical acceleration in calm level hover)
/// - Linear + quadratic aerodynamic parasite drag relative to 3D wind velocity
/// - Rotational aerodynamic damping
/// - Optional ground contact floor to prevent sub-ground penetration on landing/takeoff
/// </summary>
public sealed class AerialMultirotorDynamicsModel : IDynamicsModel
{
    private readonly AerialMultirotorParameters _params;
    private readonly MultirotorRotorSpec[] _rotors;

    public AerialMultirotorDynamicsModel(
        AerialMultirotorParameters? parameters = null,
        IEnumerable<MultirotorRotorSpec>? rotors = null)
    {
        _params = parameters ?? AerialMultirotorParameters.DefaultQuadrotor;
        _params.Validate();

        _rotors = (rotors ?? CreateDefaultQuadXRotors()).ToArray();
        if (_rotors.Length == 0)
            throw new ArgumentException("At least one rotor specification is required.", nameof(rotors));

        foreach (var rotor in _rotors)
            rotor.Validate();
    }

    public static MultirotorRotorSpec[] CreateDefaultQuadXRotors(
        double armLengthM = 0.25,
        double maxThrustPerRotorN = 18.0,
        double yawTorquePerNewtonM = 0.016)
    {
        double d = armLengthM / Math.Sqrt(2.0);
        return new[]
        {
            new MultirotorRotorSpec("rotor_fl", new Vec3(+d, +d, 0.0), new Vec3(0, 0, 1), maxThrustPerRotorN, yawTorquePerNewtonM, +1),
            new MultirotorRotorSpec("rotor_fr", new Vec3(+d, -d, 0.0), new Vec3(0, 0, 1), maxThrustPerRotorN, yawTorquePerNewtonM, -1),
            new MultirotorRotorSpec("rotor_rl", new Vec3(-d, +d, 0.0), new Vec3(0, 0, 1), maxThrustPerRotorN, yawTorquePerNewtonM, -1),
            new MultirotorRotorSpec("rotor_rr", new Vec3(-d, -d, 0.0), new Vec3(0, 0, 1), maxThrustPerRotorN, yawTorquePerNewtonM, +1)
        };
    }

    public string Name => "AerialMultirotorDynamics";
    public AerialMultirotorParameters Parameters => _params;
    public IReadOnlyList<MultirotorRotorSpec> Rotors => _rotors;

    /// <summary>
    /// Computes the exact body-frame wrench generated by individual rotor thrust commands [N],
    /// clamped to [0, MaxThrustN] per rotor (one-way multirotor propellers).
    /// </summary>
    public Wrench6Dof ComputeWrenchFromRotorThrusts(ReadOnlySpan<double> rotorThrustsN, Orientation orientation)
    {
        if (rotorThrustsN.Length != _rotors.Length)
            throw new ArgumentException($"Expected {_rotors.Length} rotor thrust values, got {rotorThrustsN.Length}.", nameof(rotorThrustsN));

        var forceBody = Vec3.Zero;
        var torqueBody = Vec3.Zero;

        for (int i = 0; i < _rotors.Length; i++)
        {
            double rawT = rotorThrustsN[i];
            if (!double.IsFinite(rawT))
                throw new ArgumentException($"Rotor '{_rotors[i].RotorId}' thrust must be finite.", nameof(rotorThrustsN));

            var spec = _rotors[i];
            double thrustN = Math.Clamp(rawT, 0.0, spec.MaxThrustN);
            var thrustVecBody = spec.UnitThrustAxis * thrustN;

            forceBody += thrustVecBody;
            torqueBody += Vec3.Cross(spec.PositionBodyM, thrustVecBody);
            // Aerodynamic drag reaction torque opposes rotor spin direction
            torqueBody += spec.UnitThrustAxis * (-spec.SpinDirection * spec.YawTorquePerNewtonM * thrustN);
        }

        return Wrench6Dof.FromBodyWrench(forceBody, torqueBody, orientation);
    }

    public double TotalMaxVerticalThrustN => _rotors.Sum(r => Math.Max(0.0, r.UnitThrustAxis.Z) * r.MaxThrustN);

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
    {
        var state = context.State;
        double massKg = context.Parameters.MassKg;

        // 1. Gravity + external propulsion wrench
        var totalForceWorld = new Vec3(0.0, 0.0, -massKg * _params.GravityMps2) + context.ExternalControlWrench.ForceWorldN;
        var totalTorqueBody = context.ExternalControlWrench.TorqueBodyNm;

        // 2. Aerodynamic drag relative to 3D wind vector
        var vRelWorld = state.LinearVelocityWorldMps - _params.WindVelocityWorldMps;
        var vRelBody = state.Orientation.WorldToBody(vRelWorld);

        double halfRho = 0.5 * _params.AirDensityKgM3;
        var aeroDragBody = new Vec3(
            -(_params.LinearAerodynamicDragNsPerM.X * vRelBody.X + halfRho * _params.QuadraticDragAreaM2.X * Math.Abs(vRelBody.X) * vRelBody.X),
            -(_params.LinearAerodynamicDragNsPerM.Y * vRelBody.Y + halfRho * _params.QuadraticDragAreaM2.Y * Math.Abs(vRelBody.Y) * vRelBody.Y),
            -(_params.LinearAerodynamicDragNsPerM.Z * vRelBody.Z + halfRho * _params.QuadraticDragAreaM2.Z * Math.Abs(vRelBody.Z) * vRelBody.Z));

        totalForceWorld += state.Orientation.BodyToWorld(aeroDragBody);

        // 3. Rotational aerodynamic damping
        var wb = state.AngularVelocityBodyRadPerSec;
        totalTorqueBody -= new Vec3(
            _params.AngularDragNmsPerRad.X * wb.X,
            _params.AngularDragNmsPerRad.Y * wb.Y,
            _params.AngularDragNmsPerRad.Z * wb.Z);

        // 4. Optional ground floor contact (prevents sinking below GroundElevationZM)
        if (_params.EnableGroundContact && state.PositionWorldM.Z < _params.GroundElevationZM)
        {
            double penetration = _params.GroundElevationZM - state.PositionWorldM.Z;
            double normalForceN = Math.Max(0.0,
                _params.GroundContactStiffnessNPerM * penetration - _params.GroundContactDampingNsPerM * state.LinearVelocityWorldMps.Z);
            totalForceWorld += new Vec3(0.0, 0.0, normalForceN);
        }

        return new Wrench6Dof(totalForceWorld, totalTorqueBody);
    }
}

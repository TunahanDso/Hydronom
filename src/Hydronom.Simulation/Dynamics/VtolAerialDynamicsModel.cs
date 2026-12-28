using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;

namespace Hydronom.Simulation.Dynamics;

/// <summary>
/// Qualification maturity of a VTOL aerodynamic dataset (HYD-V01).
/// Missing transition aerodynamics may NEVER claim production VTOL qualification;
/// they may run only under <see cref="ResearchOnly"/>.
/// </summary>
public enum VtolModelMaturity
{
    UnqualifiedQuadrotorOnly = 0,
    ResearchOnly = 1,
    ValidatedEnvelope = 2
}

/// <summary>
/// Aerodynamic flight regime of a fixed-wing VTOL platform.
/// </summary>
public enum VtolAerodynamicRegime
{
    Hover = 0,
    Transition = 1,
    FixedWingCruise = 2
}

/// <summary>
/// Geometric and aerodynamic specification for a quad-plane / fixed-wing VTOL platform.
/// </summary>
public sealed record VtolAeroSpecification(
    double MassKg,
    double WingAreaM2,
    double WingspanM,
    double AirDensityKgM3,
    double ZeroLiftCl,
    double ClAlphaPerRad,
    double MaxCl,
    double ParasiticCd0,
    double OswaldEfficiency,
    double StallAirspeedMps,
    double TransitionStartAirspeedMps,
    double CruiseMinAirspeedMps,
    double MaxLiftRotorThrustN,
    double MaxPusherThrustN,
    bool HasFixedWingSurfaces,
    bool HasForwardPusher,
    bool HasTransitionAeroData,
    string AeroDataSource)
{
    public double AspectRatio => WingAreaM2 > 1e-6 ? (WingspanM * WingspanM) / WingAreaM2 : 0.0;

    public VtolModelMaturity ResolveMaturity()
    {
        if (!HasFixedWingSurfaces || !HasForwardPusher || WingAreaM2 <= 0.0 || MaxPusherThrustN <= 0.0)
        {
            return VtolModelMaturity.UnqualifiedQuadrotorOnly;
        }

        if (!HasTransitionAeroData || string.IsNullOrWhiteSpace(AeroDataSource))
        {
            return VtolModelMaturity.ResearchOnly;
        }

        return VtolModelMaturity.ValidatedEnvelope;
    }

    public static VtolAeroSpecification FromProfile(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var active = profile.Actuation.ActiveThrusters;
        double liftThrust = active
            .Where(t => Math.Abs(t.NormalizedDirection.Z) >= 0.7)
            .Sum(t => t.MaxForwardThrustN);
        double pusherThrust = active
            .Where(t => t.NormalizedDirection.X >= 0.7 && Math.Abs(t.NormalizedDirection.Z) < 0.3)
            .Sum(t => t.MaxForwardThrustN);

        double wingArea = 0.0;
        bool hasWingArea = profile.Physical.Tags.TryGetValue("wingAreaM2", out var wingStr) &&
                           double.TryParse(wingStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out wingArea) &&
                           wingArea > 0.0;
        double wingspan = profile.Physical.Tags.TryGetValue("wingspanM", out var spanStr) &&
                          double.TryParse(spanStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var span) &&
                          span > 0.0
            ? span
            : profile.Physical.WidthM;

        bool hasTransitionData = profile.Physical.Tags.TryGetValue("transitionAeroAvailable", out var transStr) &&
                                 string.Equals(transStr, "true", StringComparison.OrdinalIgnoreCase);
        string dataSource = profile.Physical.Tags.TryGetValue("aeroDataSource", out var src) ? src : string.Empty;

        return new VtolAeroSpecification(
            MassKg: profile.Physical.Mass.MassKg,
            WingAreaM2: hasWingArea ? wingArea : 0.0,
            WingspanM: wingspan,
            AirDensityKgM3: 1.225,
            ZeroLiftCl: 0.32,
            ClAlphaPerRad: 4.8,
            MaxCl: 1.35,
            ParasiticCd0: 0.038,
            OswaldEfficiency: 0.80,
            StallAirspeedMps: 11.5,
            TransitionStartAirspeedMps: 8.0,
            CruiseMinAirspeedMps: 14.5,
            MaxLiftRotorThrustN: liftThrust,
            MaxPusherThrustN: pusherThrust,
            HasFixedWingSurfaces: hasWingArea,
            HasForwardPusher: pusherThrust > 0.0,
            HasTransitionAeroData: hasTransitionData,
            AeroDataSource: dataSource);
    }
}

/// <summary>
/// Qualification result for a VTOL profile (HYD-V01).
/// </summary>
public sealed record VtolQualificationResult(
    bool IsQualifiedForProductionVtol,
    VtolModelMaturity Maturity,
    string Reason,
    string DataSource);

/// <summary>
/// Per-step wrench and aerodynamic breakdown for VTOL flight simulation.
/// </summary>
public sealed record VtolDynamicsEvaluation(
    Wrench6Dof WrenchWorld,
    VtolAerodynamicRegime Regime,
    double GroundspeedMps,
    double AirspeedMps,
    double AngleOfAttackRad,
    double WingLiftN,
    double WingDragN,
    double LiftRotorThrustN,
    double PusherThrustN,
    double TransitionBlendFactor,
    double ElectricalPowerW);

/// <summary>
/// Physics model separating hover rotor lift, fixed-wing aerodynamic cruise, and transition blending
/// while keeping airspeed strictly distinct from groundspeed in wind (HYD-V01 / HYD-V02).
/// </summary>
public sealed class VtolAerialDynamicsModel
{
    public const double GravityMps2 = 9.80665;

    public VtolAeroSpecification Spec { get; }
    public VtolModelMaturity Maturity { get; }

    public VtolAerialDynamicsModel(VtolAeroSpecification spec)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        Maturity = spec.ResolveMaturity();
    }

    public VtolQualificationResult EvaluateQualification(bool allowResearchOnly = false)
    {
        return Maturity switch
        {
            VtolModelMaturity.ValidatedEnvelope => new VtolQualificationResult(
                true,
                Maturity,
                "Validated fixed-wing + rotor + transition aerodynamic envelope.",
                Spec.AeroDataSource),
            VtolModelMaturity.ResearchOnly => new VtolQualificationResult(
                false,
                Maturity,
                allowResearchOnly
                    ? "Transition aerodynamic dataset missing; permitted ONLY under ResearchOnly tag (not production VTOL qualified)."
                    : "Transition aerodynamic dataset missing; rejected for production VTOL acceptance.",
                Spec.AeroDataSource),
            _ => new VtolQualificationResult(
                false,
                VtolModelMaturity.UnqualifiedQuadrotorOnly,
                "Simple quadrotor / non-fixed-wing profile cannot qualify for full VTOL acceptance.",
                Spec.AeroDataSource)
        };
    }

    /// <summary>
    /// Computes continuous 6-DOF aerodynamic + propulsion wrench in ENU world frame.
    /// No position or momentum discontinuity occurs when <paramref name="requestedRegime"/> changes:
    /// rotor lift and wing lift are blended smoothly by actual airspeed and commanded thrust.
    /// </summary>
    public VtolDynamicsEvaluation ComputeWrench(
        RigidBody6DofState state,
        Vec3 windWorldMps,
        double commandedLiftRotorThrustN,
        double commandedPusherThrustN,
        double commandedPitchRad,
        Vec3 bodyControlTorqueNm,
        VtolAerodynamicRegime requestedRegime,
        bool allowResearchOnly = false)
    {
        if (Maturity == VtolModelMaturity.UnqualifiedQuadrotorOnly &&
            requestedRegime != VtolAerodynamicRegime.Hover)
        {
            throw new InvalidOperationException(
                "Unqualified quadrotor profile cannot execute VTOL transition or fixed-wing cruise.");
        }

        if (Maturity == VtolModelMaturity.ResearchOnly &&
            requestedRegime == VtolAerodynamicRegime.Transition &&
            !allowResearchOnly)
        {
            throw new InvalidOperationException(
                "Transition aerodynamic data is missing; transition execution requires explicit ResearchOnly mode.");
        }

        // True airspeed vector = ground velocity - ambient wind velocity (world ENU).
        Vec3 airVelWorld = new(
            state.LinearVelocityWorldMps.X - windWorldMps.X,
            state.LinearVelocityWorldMps.Y - windWorldMps.Y,
            state.LinearVelocityWorldMps.Z - windWorldMps.Z);

        double groundspeed = Math.Sqrt(
            state.LinearVelocityWorldMps.X * state.LinearVelocityWorldMps.X +
            state.LinearVelocityWorldMps.Y * state.LinearVelocityWorldMps.Y);
        double airspeedHorizontal = Math.Sqrt(
            airVelWorld.X * airVelWorld.X +
            airVelWorld.Y * airVelWorld.Y);
        double airspeed = airVelWorld.Length;

        double liftCmd = Math.Clamp(commandedLiftRotorThrustN, 0.0, Spec.MaxLiftRotorThrustN);
        double pusherCmd = Math.Clamp(commandedPusherThrustN, 0.0, Spec.MaxPusherThrustN);

        // Smooth transition blend factor driven by true airspeed (not groundspeed!).
        double blend = 0.0;
        if (Spec.HasFixedWingSurfaces && airspeed > 1e-3)
        {
            double span = Math.Max(0.5, Spec.CruiseMinAirspeedMps - Spec.TransitionStartAirspeedMps);
            blend = Math.Clamp((airspeedHorizontal - Spec.TransitionStartAirspeedMps) / span, 0.0, 1.0);
        }

        // Angle of attack from pitch minus flight-path climb angle.
        double gamma = airspeedHorizontal > 0.5 ? Math.Atan2(airVelWorld.Z, airspeedHorizontal) : 0.0;
        double alpha = Math.Clamp(commandedPitchRad - gamma, -0.25, 0.28);

        double wingLiftN = 0.0;
        double wingDragN = 0.0;
        if (Spec.HasFixedWingSurfaces && airspeed > 0.2)
        {
            double q = 0.5 * Spec.AirDensityKgM3 * airspeed * airspeed;
            double cl = Math.Clamp(Spec.ZeroLiftCl + Spec.ClAlphaPerRad * alpha, -0.6, Spec.MaxCl);
            double ar = Math.Max(1.0, Spec.AspectRatio);
            double cdInduced = (cl * cl) / (Math.PI * ar * Math.Max(0.3, Spec.OswaldEfficiency));
            double cd = Spec.ParasiticCd0 + cdInduced;

            wingLiftN = q * Spec.WingAreaM2 * cl;
            wingDragN = q * Spec.WingAreaM2 * cd;
        }

        // Heading unit vector in world XY from vehicle yaw.
        double yawRad = state.Orientation.YawDeg * (Math.PI / 180.0);
        double hx = Math.Cos(yawRad);
        double hy = Math.Sin(yawRad);

        // Air-relative drag opposes air velocity smoothly.
        double bodyParasiticDragX = -0.18 * airVelWorld.X - 0.06 * Math.Abs(airVelWorld.X) * airVelWorld.X;
        double bodyParasiticDragY = -0.35 * airVelWorld.Y - 0.14 * Math.Abs(airVelWorld.Y) * airVelWorld.Y;
        double bodyParasiticDragZ = -0.55 * airVelWorld.Z - 0.22 * Math.Abs(airVelWorld.Z) * airVelWorld.Z;

        Vec3 wingDragWorld = airspeed > 1e-3
            ? new Vec3(
                -wingDragN * (airVelWorld.X / airspeed),
                -wingDragN * (airVelWorld.Y / airspeed),
                -wingDragN * (airVelWorld.Z / airspeed))
            : Vec3.Zero;

        // Forward pusher thrust along body heading + hover lift rotors along +Z + wing lift along +Z - gravity.
        double fx = pusherCmd * hx + wingDragWorld.X + bodyParasiticDragX;
        double fy = pusherCmd * hy + wingDragWorld.Y + bodyParasiticDragY;
        double fz = liftCmd + wingLiftN + wingDragWorld.Z + bodyParasiticDragZ - (Spec.MassKg * GravityMps2);

        // Simple aerodynamic rotational damping.
        Vec3 dampedTorque = new(
            bodyControlTorqueNm.X - 0.22 * state.AngularVelocityBodyRadPerSec.X,
            bodyControlTorqueNm.Y - 0.28 * state.AngularVelocityBodyRadPerSec.Y,
            bodyControlTorqueNm.Z - 0.24 * state.AngularVelocityBodyRadPerSec.Z);

        // Electrical power estimate: hover rotors use induced power (~12 W/N), cruise pusher is much more efficient (~4.5 W/N).
        double powerW = 35.0 + liftCmd * 11.5 + pusherCmd * 4.8;

        VtolAerodynamicRegime effectiveRegime = requestedRegime switch
        {
            VtolAerodynamicRegime.FixedWingCruise when blend >= 0.99 => VtolAerodynamicRegime.FixedWingCruise,
            VtolAerodynamicRegime.Hover when blend <= 0.01 && pusherCmd < 1.0 => VtolAerodynamicRegime.Hover,
            _ => VtolAerodynamicRegime.Transition
        };

        return new VtolDynamicsEvaluation(
            WrenchWorld: new Wrench6Dof(new Vec3(fx, fy, fz), dampedTorque),
            Regime: effectiveRegime,
            GroundspeedMps: groundspeed,
            AirspeedMps: airspeed,
            AngleOfAttackRad: alpha,
            WingLiftN: wingLiftN,
            WingDragN: wingDragN,
            LiftRotorThrustN: liftCmd,
            PusherThrustN: pusherCmd,
            TransitionBlendFactor: blend,
            ElectricalPowerW: powerW);
    }
}

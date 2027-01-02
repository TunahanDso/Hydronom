using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Integration;

namespace Hydronom.PhysicsValidation;

public static class PlantAdapters
{
    public static Vec3 ToVec(LabVec3 v) => new(v.X, v.Y, v.Z);

    public static VehicleState IntegrateMarine(
        VehicleState state,
        LabProfile profile,
        Vec3 forceBody,
        Vec3 torqueBody,
        double dt,
        bool zeroDrag = false,
        double? maxSpeed = null)
    {
        var loaded = state.ClearForces() with
        {
            LinearForce = state.Orientation.BodyToWorld(forceBody),
            AngularTorque = torqueBody
        };
        var lin = zeroDrag ? Vec3.Zero : ToVec(profile.LiveLinearDrag);
        var quad = zeroDrag ? Vec3.Zero : ToVec(profile.LiveQuadraticDrag);
        var alin = zeroDrag ? Vec3.Zero : ToVec(profile.LiveAngularLinearDrag);
        var aquad = zeroDrag ? Vec3.Zero : ToVec(profile.LiveAngularQuadraticDrag);
        return loaded.IntegrateMarine(
            dt,
            profile.MassKg,
            ToVec(profile.InertiaKgM2),
            lin,
            quad,
            alin,
            aquad,
            maxSpeed ?? Math.Max(profile.MaxSimulationSpeedMps, 50.0),
            profile.MaxSimulationAngularSpeedDegps);
    }

    public static VehicleState IntegrateAdvanced(
        VehicleState state,
        double massKg,
        Vec3 inertia,
        Vec3 forceWorld,
        Vec3 torqueBody,
        double dt,
        PhysicsIntegrationOptions? options = null)
    {
        var body = new RigidBodyProperties(massKg, inertia, 100.0, 720.0);
        var loads = new PhysicsLoads(forceWorld, torqueBody);
        return state.IntegrateAdvanced(dt, body, loads, options ?? PhysicsIntegrationOptions.Default, out _);
    }

    public static RigidBody6DofParameters LibraryParameters(LabProfile profile, bool addedMass = false)
        => new(
            profile.MassKg,
            InertiaTensor3x3.FromDiagonal(ToVec(profile.InertiaKgM2)),
            ToVec(profile.CenterOfMassM),
            addedMass ? ToVec(profile.AddedMassKg) : Vec3.Zero);

    public static SimulationEngine CreateLibraryEngine(
        LabProfile profile,
        IDynamicsModel model,
        double dt,
        RigidBody6DofState? initial = null,
        bool addedMass = false)
    {
        var clock = new DeterministicSimulationClock(fixedStep: TimeSpan.FromSeconds(dt));
        return new SimulationEngine(
            LibraryParameters(profile, addedMass),
            model,
            clock,
            initial ?? RigidBody6DofState.Zero,
            IntegrationMethod.RungeKutta4);
    }

    public static MarineHydrodynamicsModel MarineModel(LabProfile profile, OceanEnvironmentField? env = null, bool gravity = true)
    {
        var buoyancy = new VehicleBuoyancyProfile(
            profile.BuoyancyEnabled,
            profile.DisplacedVolumeM3,
            ToVec(profile.CenterOfBuoyancyM),
            profile.FluidDensityKgM3,
            0.0,
            false);
        var hydro = new VehicleHydrodynamicProfile(
            profile.HydroEnabled,
            ToVec(profile.LinearDrag),
            ToVec(profile.QuadraticDrag),
            ToVec(profile.AngularLinearDrag),
            ToVec(profile.AngularQuadraticDrag),
            profile.AddedMassKg.X,
            profile.AddedMassKg.Y,
            profile.AddedMassKg.Z);
        return new MarineHydrodynamicsModel(buoyancy, hydro, env, includeGravity: gravity);
    }

    public static double QuaternionNorm(Orientation o)
        => AnalyticReferences.QuaternionNorm(o.Qw, o.Qx, o.Qy, o.Qz);
}

public sealed class SlopeTerrainHeightField : ITerrainHeightField
{
    private readonly double _slopeRad;
    private readonly double _mu;
    private readonly double _crr;

    public SlopeTerrainHeightField(double slopeRad, double frictionCoefficient, double rollingResistanceCoefficient)
    {
        _slopeRad = slopeRad;
        _mu = frictionCoefficient;
        _crr = rollingResistanceCoefficient;
    }

    public string Name => "LabSlope";

    public TerrainSurfaceSample Sample(double worldXM, double worldYM)
    {
        double height = worldXM * Math.Tan(_slopeRad);
        var normal = new Vec3(-Math.Sin(_slopeRad), 0.0, Math.Cos(_slopeRad));
        return new TerrainSurfaceSample(height, normal, _slopeRad, _mu, _crr);
    }
}

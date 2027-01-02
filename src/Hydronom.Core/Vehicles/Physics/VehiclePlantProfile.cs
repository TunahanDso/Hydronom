using System.Globalization;
using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;

namespace Hydronom.Core.Vehicles.Physics;

/// <summary>Makes the simulated body of a vehicle from its profile. The Runtime, the fleet simulation and the physics laboratory use the same one.</summary>
public static class VehiclePlantProfile
{
    /// <summary>Drag of the bluff body of a ground vehicle in air. An assumption: nothing was measured.</summary>
    private const double GroundDragCoefficient = 0.9, AirDensityKgM3 = 1.225;
    /// <summary>Inertia of one wheel with its geared motor at the rim, as a share of the vehicle. An assumption.</summary>
    private const double WheelMassShare = 0.05;

    /// <param name="massKg">Mass of the body. More mass than in the profile does not make the hull larger: ballast inside a hull leaves its volume as it was.</param>
    /// <param name="addedVolumeM3">Water that the body displaces beyond its profile: a load that hangs on it, a float, or water that it carries along (<see cref="CarriedWaterM3"/>).</param>
    /// <param name="linearDrag">Drag that the integrator uses. The caller decides whether the drag of the profile is enabled.</param>
    public static VehiclePlantModel Model(VehicleProfile profile, double massKg, Vec3 inertia, Vec3 linearDrag, Vec3 quadraticDrag, Vec3 angularLinearDrag, Vec3 angularQuadraticDrag,
        double gravityMps2 = 9.80665, double waterDensityKgM3 = 1000, double addedVolumeM3 = 0)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var body = profile.Physical;
        var sim = profile.Simulation;
        var com = body.Mass.CenterOfMassM;
        double length = body.LengthM, width = body.WidthM, height = body.HeightM;
        double density = body.Buoyancy is { FluidDensityKgM3: > 500 } b ? b.FluidDensityKgM3 : waterDensityKgM3;
        var model = new VehiclePlantModel(PlantMedium.Underwater, massKg, inertia, com, linearDrag, quadraticDrag, angularLinearDrag, angularQuadraticDrag,
            SpeedEnvelopeMps: sim.MaxSimulationSpeedMps > 0 ? sim.MaxSimulationSpeedMps : double.PositiveInfinity, GravityMps2: gravityMps2);
        switch (sim.Medium)
        {
            case SimMediumKind.Air:
                // The origin of an aircraft lies between its feet, its mass half its height above them.
                return model with
                {
                    Medium = PlantMedium.Air, CenterOfMassM = new(com.X, com.Y, Math.Max(com.Z, 0.5 * height)), LinearDragBody = AerialFlightPhysics.FuselageDragNPerMps(body.Hydrodynamics?.LinearDrag),
                    QuadraticDragBody = Vec3.Zero, Gear = new(Tag(body, "gearHalfBaseM") ?? 0.25 * length, Tag(body, "gearHalfTrackM") ?? 0.15 * width, 0)
                };
            case SimMediumKind.Ground:
                double air = 0.5 * AirDensityKgM3 * GroundDragCoefficient * height;
                return model with
                {
                    Medium = PlantMedium.Ground, CenterOfMassM = new(com.X, com.Y, Math.Max(com.Z, 0.1 * height)), QuadraticDragBody = quadraticDrag + new Vec3(air * width, air * length, 0),
                    Gear = new(0.5 * (Tag(body, "wheelbaseM") ?? 0.8 * length), 0.5 * (Tag(body, "trackWidthM") ?? 0.9 * width), 0, WheelMassShare * massKg, 1.5 * sim.MaxSimulationSpeedMps)
                };
            case SimMediumKind.SurfaceWater:
                var hull = new HullGeometry(massKg / density, density, body.Buoyancy?.CenterOfBuoyancyM ?? Vec3.Zero, length, width, height, Tag(body, "waterplaneCoefficient") ?? HullGeometry.AssumedWaterplaneCoefficient);
                return model with { Medium = PlantMedium.WaterSurface, Hull = hull, Gear = new(0.4 * length, 0.4 * width, -hull.DraftM(massKg)) };
            default:
                // Without a volume nobody knows the net buoyancy. Such a body counts as neutral.
                if (body.Buoyancy is not { Enabled: true, DisplacedVolumeM3: > 0 } known || !sim.EnableBuoyancy) return model;
                double volume = known.DisplacedVolumeM3 + addedVolumeM3;
                if (!(volume > 0)) throw new ArgumentOutOfRangeException(nameof(addedVolumeM3));
                return model with
                {
                    Hull = new(volume, density, known.CenterOfBuoyancyM, length, width, height), Gear = new(0.4 * length, 0.4 * width, -0.5 * height)
                };
        }
    }

    /// <summary>
    /// Volume of the water that a submerged body carries inside or around its hull when all of its extra mass is such water: more to accelerate, but no more weight in water.
    /// This is one of several ways to be heavier than the profile. Ballast adds mass and no volume, a load adds both.
    /// </summary>
    public static double CarriedWaterM3(VehicleProfile profile, double massKg, double waterDensityKgM3 = 1000) =>
        (massKg - profile.Physical.Mass.MassKg) / (profile.Physical.Buoyancy is { FluidDensityKgM3: > 500 } b ? b.FluidDensityKgM3 : waterDensityKgM3);

    private static double? Tag(VehiclePhysicalProfile body, string key) =>
        body.Tags is { } t && t.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) && v > 0 ? v : null;
}

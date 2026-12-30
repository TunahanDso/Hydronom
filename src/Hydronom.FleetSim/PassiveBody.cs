using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Physics;

namespace Hydronom.FleetSim;

/// <summary>
/// Motion of a vehicle whose Runtime is gone. Nobody commands it any more, but gravity, buoyancy, drag, wind and current go on acting on the same mass.
/// It uses the values of the vehicle profile and has no control of any kind.
/// </summary>
public static class PassiveBody
{
    private const double Gravity = AerialFlightPhysics.StandardGravityMps2;

    /// <param name="flow">Wind for a body in the air, current for one in the water.</param>
    /// <param name="force">Wind and waves on a floating hull, in the world frame.</param>
    public static (Vec3 Position, Vec3 Velocity) Step(VehiclePhysicalProfile body, bool rotorcraft, double halfHeightM, Vec3 position, Vec3 velocity, double yawDeg, Vec3 flow, Vec3 force, double groundZ, double dt)
    {
        double mass = Math.Max(0.1, body.Mass.MassKg);
        if (rotorcraft)
        {
            double floor = Math.Max(0, groundZ);
            if (position.Z <= floor) return (position, Vec3.Zero); // It lies where it came down.
            var level = new Orientation(0, 0, yawDeg);
            var net = level.BodyToWorld(AerialFlightPhysics.ApplyGravityAndAerodynamicDrag(Vec3.Zero, level, velocity - flow, mass, body.Hydrodynamics.LinearDrag));
            velocity += net * (dt / mass);
            position += velocity * dt;
            return position.Z <= floor ? (position with { Z = floor }, Vec3.Zero) : (position, velocity);
        }
        var h = body.Hydrodynamics;
        double c = Math.Cos(yawDeg * Math.PI / 180), s = Math.Sin(yawDeg * Math.PI / 180), rx = velocity.X - flow.X, ry = velocity.Y - flow.Y;
        // Drag along and across the hull, solved implicitly so that a light hull cannot swing through the speed of the water.
        double u = rx * c + ry * s, v = -rx * s + ry * c, fu = force.X * c + force.Y * s, fv = -force.X * s + force.Y * c;
        static double Slow(double speed, double push, double m, double linear, double quadratic, double dt) => (speed + push / m * dt) / (1 + (linear + quadratic * Math.Abs(speed)) / m * dt);
        u = Slow(u, fu, mass + h.AddedMassSurgeKg, h.LinearDrag.X, h.QuadraticDrag.X, dt);
        v = Slow(v, fv, mass + h.AddedMassSwayKg, h.LinearDrag.Y, h.QuadraticDrag.Y, dt);
        double w = 0, z = position.Z;
        if (z < -halfHeightM && body.Buoyancy.Enabled)
        {
            double lift = (body.Buoyancy.FluidDensityKgM3 * body.Buoyancy.DisplacedVolumeM3 - mass) * Gravity;
            w = Slow(velocity.Z, lift, mass + h.AddedMassHeaveKg, h.LinearDrag.Z, h.QuadraticDrag.Z, dt);
            z = Math.Min(-halfHeightM, z + w * dt);
            if (z <= groundZ + halfHeightM) (z, w) = (Math.Max(position.Z, groundZ + halfHeightM), 0);
        }
        var next = new Vec3(u * c - v * s + flow.X, u * s + v * c + flow.Y, w);
        return (new(position.X + next.X * dt, position.Y + next.Y * dt, z), next);
    }
}

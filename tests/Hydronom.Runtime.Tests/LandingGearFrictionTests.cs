using System;
using System.Reflection;
using Hydronom.Core.Domain;
using Hydronom.Core.World;
using Hydronom.Runtime.Hosting;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>An aircraft on its gear is held by friction, which cannot be larger than the ground pressure allows.</summary>
public sealed class LandingGearFrictionTests
{
    private static VehicleState Clamp(Vec3 position, Vec3 velocity)
    {
        var method = typeof(RuntimeAutonomyHost).Assembly.GetType("Program")!.GetMethod("ApplyEnvironmentBoundaryClamp", BindingFlags.NonPublic | BindingFlags.Static)!;
        var environment = new EnvironmentSample(); // The ground is at height zero.
        var state = new VehicleState(position, Orientation.Zero, velocity, new Vec3(0, 0, 0.5), Vec3.Zero, Vec3.Zero);
        return (VehicleState)method.Invoke(null, [state, environment, true])!;
    }

    [Fact]
    public void Slow_drift_ends_on_the_ground()
    {
        var s = Clamp(new(3, 4, -0.02), new(0.1, 0, -0.5));
        Assert.Equal(new Vec3(3, 4, 0), s.Position);
        Assert.Equal(Vec3.Zero, s.LinearVelocity);
        Assert.Equal(Vec3.Zero, s.AngularVelocity);
    }

    [Fact]
    public void Fast_slide_loses_only_what_the_ground_pressure_allows()
    {
        var s = Clamp(new(0, 0, -0.02), new(3, 4, -0.5)); // 5 m/s, and friction takes 0.6 * 0.5.
        Assert.Equal(4.7, Math.Sqrt(s.LinearVelocity.X * s.LinearVelocity.X + s.LinearVelocity.Y * s.LinearVelocity.Y), 9);
        Assert.Equal(0.75, s.LinearVelocity.X / s.LinearVelocity.Y, 9);
    }

    [Fact]
    public void Flight_above_the_ground_is_not_touched()
    {
        var s = Clamp(new(0, 0, 0.5), new(3, 4, -0.5));
        Assert.Equal(new Vec3(3, 4, -0.5), s.LinearVelocity);
        Assert.Equal(0.5, s.AngularVelocity.Z);
    }
}

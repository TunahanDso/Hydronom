using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules.Control;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>An aircraft that has to come down on a deck of 2.6 by 2.4 m needs its place over it to a few decimetres, also in wind and while the deck moves.</summary>
public sealed class HoverOverDeckTests
{
    /// <param name="wind">Air over ground, east and north.</param>
    /// <param name="deck">Speed of the deck, east and north.</param>
    [Theory]
    [InlineData(0, 0, 0, 0, 0)]
    [InlineData(5, 0, 0, 0, 180)]
    [InlineData(5, 0, 0, 0, 90)]
    [InlineData(-3, 4, 0.6, 0.3, 0)]
    [InlineData(4, -4, -0.8, 0, 135)]
    public void It_stays_over_a_moving_deck(double windEast, double windNorth, double deckEast, double deckNorth, double yaw)
    {
        const double mass = 8.5, dt = 0.05;
        var inertia = new Vec3(0.55, 0.72, 0.88);
        var plant = new VehiclePlant(new(PlantMedium.Air, mass, inertia, new(0, 0, 0.15), new(1.5, 3.5, 2.0), Vec3.Zero, new(0.3, 0.3, 0.3), Vec3.Zero) { Gear = new(0.36, 0.36, 0) });
        double hover = AerialFlightPhysics.ComputeHoverThrustN(mass);
        var control = new PlatformControlModule();
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with { HoverGravityTrimN = hover, MaxPositiveHeaveN = 152, AirSurgeDragNPerMps = 1.5, AirYawInertiaKgM2 = inertia.Z, SurgeForceLimitN = 42 });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with { PositiveSurgeAuthority = 42, PositiveYawAuthority = 1.14, NegativeYawAuthority = 1.14, CanGenerateYawMoment = true, YawConfidence = 0.5 });
        var state = VehicleState.Zero with { Position = new Vec3(3, -2, 6), Orientation = new Orientation(0, 0, yaw + 60) };
        var air = new PlantSurroundings { FlowWorldMps = new(windEast, windNorth, 0) };
        double force = hover, push = 0, tx = 0, ty = 0, tz = 0, worst = 0, lean = 0, height = 0, slip = 0;
        for (int i = 0; i * dt < 60; i++)
        {
            double t = i * dt;
            var velocity = new Vec3(deckEast, deckNorth, 0);
            var place = new Vec3(deckEast * t, deckNorth * t, 4);
            control.Hover = new(place, velocity, yaw);
            var c = control.Update(new ControlIntent(ControlIntentKind.HoldPosition, place, yaw, 0, 9, 0, true, true, false, 0, "test"), state, dt).Command;
            Assert.InRange(c.Fx, 0, 42);
            Assert.Equal(0, c.Fy);
            // Drives answer with a lag of a tenth of a second.
            double k = dt / 0.1;
            (force, push, tx, ty, tz) = (force + (c.Fz - force) * k, push + (c.Fx - push) * k, tx + (c.Tx - tx) * k, ty + (c.Ty - ty) * k, tz + (c.Tz - tz) * k);
            state = plant.Step(state, new Vec3(push, 0, force), new Vec3(tx, ty, tz), dt, air, out _);
            lean = Math.Max(lean, Math.Max(Math.Abs(state.Orientation.RollDeg), Math.Abs(state.Orientation.PitchDeg)));
            if (t < 35) continue;
            place += velocity * dt;
            worst = Math.Max(worst, Math.Sqrt(Math.Pow(state.Position.X - place.X, 2) + Math.Pow(state.Position.Y - place.Y, 2)));
            slip = Math.Max(slip, Math.Sqrt(Math.Pow(state.LinearVelocity.X - deckEast, 2) + Math.Pow(state.LinearVelocity.Y - deckNorth, 2)));
            height = Math.Max(height, Math.Abs(state.Position.Z - 4));
        }
        Assert.InRange(worst, 0, 0.1);
        Assert.InRange(slip, 0, 0.05);
        Assert.InRange(height, 0, 0.1);
        Assert.InRange(lean, 0, 18); // Side wind of 5 m/s: 17.5 N against 83 N of weight are 12 degrees at rest.
        Assert.InRange(Math.Abs(state.Orientation.YawDeg - yaw + 360 * Math.Round((yaw - state.Orientation.YawDeg) / 360)), 0, 1);
    }

    [Fact]
    public void Without_a_goal_nothing_changes()
    {
        var state = VehicleState.Zero with { Position = new Vec3(1, 2, 5), LinearVelocity = new Vec3(0.3, 0.1, 0) };
        ControlOutput Once(HoverGoal? goal, bool then)
        {
            var control = new PlatformControlModule { Hover = goal };
            control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with { HoverGravityTrimN = 83.4, MaxPositiveHeaveN = 152, AirSurgeDragNPerMps = 1.5, AirYawInertiaKgM2 = 0.9 });
            var intent = new ControlIntent(ControlIntentKind.HoldPosition, new Vec3(0, 0, 5), 0, 0, 5, 0, true, true, false, 0, "test");
            var first = control.Update(intent, state, 0.05);
            if (!then) return first;
            control.Hover = null;
            return control.Update(intent, state, 0.05);
        }
        Assert.NotEqual(Once(null, false).Command, Once(new(new(0, 0, 5), Vec3.Zero, 0), false).Command);
        Assert.Equal(Once(null, true).Command, Once(new(new(0, 0, 5), Vec3.Zero, 0), true).Command);
    }
}

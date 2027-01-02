using Hydronom.Core.Domain;
using Xunit;

namespace Hydronom.Core.Tests.Domain;

/// <summary>The simulated body against closed forms, conservation and the contact with ground and deck.</summary>
public sealed class VehiclePlantTests
{
    private const double G = 9.80665;
    private static readonly GroundPlane Level = new(0, 0, 0);

    private static VehiclePlantModel Copter(double massKg = 8.5) => new(PlantMedium.Air, massKg, new(0.6, 0.7, 1.1), new(0, 0, 0.2), new(1.5, 2.5, 4), Vec3.Zero, new(0.2, 0.2, 0.2), Vec3.Zero, Gear: new(0.35, 0.3, 0));
    private static VehiclePlantModel Rover(double massKg = 38) => new(PlantMedium.Ground, massKg, new(2.2, 3.8, 5), new(0, 0, 0.12), Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Gear: new(0.425, 0.325, 0, 1.9, 6.75));

    private static VehicleState At(double x = 0, double y = 0, double z = 0, Vec3 velocity = default, Orientation? turned = null) =>
        VehicleState.Zero with { Position = new(x, y, z), LinearVelocity = velocity, Orientation = turned ?? Orientation.Zero };

    private static VehicleState Run(VehiclePlant plant, VehicleState state, double seconds, PlantSurroundings around, out PlantStepReport last, Vec3 force = default, Vec3 torque = default, double dt = 0.05)
    {
        last = null!;
        for (int i = 0; i < Math.Round(seconds / dt); i++) state = plant.Step(state, force, torque, dt, around, out last);
        return state;
    }

    [Fact]
    public void Aircraft_StandsOnTheGround_AndTheGroundCarriesItsWeight()
    {
        var end = Run(new(Copter()), At(z: 0.05), 3, new() { Ground = Level }, out var last);
        Assert.InRange(end.Position.Z, -0.002, 0.012);
        Assert.InRange(end.LinearVelocity.Length, 0, 1e-3);
        Assert.Equal(8.5 * G, last.GroundReactionWorldN.Z, 0.05);
        Assert.Equal(4, last.FeetOnGround);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.5)]
    public void Impact_DoesNotGiveEnergyBack(double sinkMps)
    {
        var plant = new VehiclePlant(Copter());
        var state = At(z: 0.02, velocity: new(0, 0, -sinkMps));
        double fastest = 0;
        for (int i = 0; i < 40; i++) { state = plant.Step(state, Vec3.Zero, Vec3.Zero, 0.05, new() { Ground = Level }, out _); fastest = Math.Max(fastest, state.LinearVelocity.Z); }
        Assert.InRange(fastest, 0, 0.4 * sinkMps);
    }

    [Fact]
    public void ShortStepsAndLongSteps_EndAtTheSamePlace()
    {
        VehicleState Go(double dt) => Run(new(Rover()), At(), 2, new() { Ground = Level }, out _, new(60, 0, 0), new(0, 0, 25), dt);
        var (a, b) = (Go(0.01), Go(0.1));
        Assert.InRange((a.Position - b.Position).Length, 0, 1e-3);
        Assert.Equal(a.Orientation.YawDeg, b.Orientation.YawDeg, 0.05);
    }

    [Theory]
    [InlineData(0.6)]
    [InlineData(0.25)]
    public void SkidSteering_TurnsOnlyWhenTheMomentScrubsTheTyres(double friction)
    {
        var m = Rover();
        double stall = friction * m.MassKg * G * m.Gear!.HalfBaseM * m.Gear.HalfTrackM / Math.Sqrt(m.Gear.HalfBaseM * m.Gear.HalfBaseM + m.Gear.HalfTrackM * m.Gear.HalfTrackM);
        double RateDegps(double moment) => Run(new(m), At(), 2, new() { Ground = Level with { Friction = friction } }, out _, torque: new(0, 0, moment)).AngularVelocity.Z;
        Assert.InRange(RateDegps(0.1 * stall), -0.01, 0.5);
        Assert.InRange(RateDegps(0.8 * stall), -0.01, 2);
        Assert.True(RateDegps(1.2 * stall) > 40);
    }

    [Fact]
    public void WheelsSpin_WhenTheMotorAsksForMoreThanTheGroundGives()
    {
        var end = Run(new(Rover()), At(), 1, new() { Ground = Level with { Friction = 0.15 } }, out var last, new(200, 0, 0));
        Assert.True(last.SlipRatio![0] > 0.5, $"slip {last.SlipRatio[0]:F2}");
        Assert.InRange(last.TractionWorldN.X, 0, 0.15 * 38 * G + 0.1);
        Assert.InRange(end.LinearVelocity.X, 0, 0.15 * G + 0.01);
        Assert.True(last.SlidingLossJ > 0);
    }

    [Fact]
    public void RollingResistance_StopsACoastingVehicle_AndSoftGroundCostsEnergy()
    {
        var plant = new VehiclePlant(Rover() with { Gear = new(0.425, 0.325, 0, 1.9, 6.75) });
        var state = Run(plant, At(velocity: new(2, 0, 0)), 0.05, new() { Ground = Level with { RollingResistance = 0.12 } }, out var last, new(1e-6, 0, 0));
        Assert.True(last.RollingLossJ > 0);
        state = Run(plant, state, 4, new() { Ground = Level with { RollingResistance = 0.12 } }, out _, new(1e-6, 0, 0));
        Assert.InRange(state.LinearVelocity.X, -0.01, 0.05);
    }

    [Fact]
    public void Hull_FloatsAtItsDraft_FollowsTheWaves_AndRightsItself()
    {
        var hull = new HullGeometry(0.0165, 1000, Vec3.Zero, 1.35, 0.68, 0.3);
        var plant = new VehiclePlant(new(PlantMedium.WaterSurface, 16.5, new(0.9, 2.4, 2.8), Vec3.Zero, new(6, 14, 20), new(11, 30, 40), new(2, 2, 3), Vec3.Zero, hull));
        var rest = Run(plant, At(turned: new(12, 0, 0)), 15, new() { SurfaceZ = 0.3, SurfaceSlopeY = Math.Tan(5 * Math.PI / 180) }, out var last);
        Assert.Equal(0.3, rest.Position.Z, 1e-3);
        Assert.Equal(5, rest.Orientation.RollDeg, 0.05);
        Assert.Equal(16.5 * G, last.BuoyancyWorldN.Z, 0.05);
    }

    [Fact]
    public void Deck_CarriesTheAircraftAlong_AndTheReactionIsEqualAndOpposite()
    {
        var deck = new MovingDeck(new(0, 0, 0.5), Orientation.Zero, new(0.6, 0, 0), Vec3.Zero, 1.2, 1.2);
        var plant = new VehiclePlant(Copter());
        var state = At(z: 0.55, velocity: new(0.6, 0, -0.3));
        PlantStepReport last = null!;
        for (int i = 0; i < 80; i++)
        {
            state = plant.Step(state, Vec3.Zero, Vec3.Zero, 0.05, new() { Ground = new(0, 0, -3), Deck = deck with { CenterM = new(0.6 * 0.05 * i, 0, 0.5) } }, out last);
            var sum = last.GroundReactionWorldN + last.TractionWorldN + last.ForceOnDeckWorldN;
            Assert.InRange(sum.Length, 0, 1e-9);
        }
        Assert.Equal(4, last.FeetOnDeck);
        Assert.Equal(0.6, state.LinearVelocity.X, 1e-3);
        Assert.InRange(state.Position.X - 0.6 * 4, -0.15, 0.05);
    }

    [Fact]
    public void BesideTheDeck_ThereIsNoSupport()
    {
        var end = Run(new(Copter()), At(x: 1.7, z: 0.55), 1, new() { Ground = new(0, 0, -3), Deck = new(new(0, 0, 0.5), Orientation.Zero, Vec3.Zero, Vec3.Zero, 1.2, 1.2) }, out var last);
        Assert.Equal(0, last.FeetOnDeck);
        Assert.True(end.Position.Z < -2);
    }

    [Fact]
    public void ClosedClamps_HoldAgainstLift_UntilTheirForceIsExceeded()
    {
        double Height(double holdN) => Run(new(Copter()), At(z: 0.5), 2, new() { Ground = new(0, 0, -3), Deck = new(new(0, 0, 0.5), Orientation.Zero, Vec3.Zero, Vec3.Zero, 1.2, 1.2, ClampHoldN: holdN) }, out _, new(0, 0, 8.5 * G + 60)).Position.Z;
        Assert.InRange(Height(40), 0.47, 0.53); // 4 x 40 N against 60 N
        Assert.True(Height(5) > 2);             // 4 x 5 N against 60 N
    }

    [Fact]
    public void DiverBreaksTheSurface_AndLosesItsBuoyancyThere()
    {
        var hull = new HullGeometry(0.0137, 1000, new(0, 0, 0.05), 0.9, 0.3, 0.28);
        var plant = new VehiclePlant(new(PlantMedium.Underwater, 13.5, new(0.3, 0.9, 1), Vec3.Zero, new(9, 14, 16), new(18, 40, 45), new(2, 2, 2), Vec3.Zero, hull));
        var end = Run(plant, At(z: -2), 60, new(), out var last);
        double floating = 0.5 * 0.28 - 0.28 * 13.5 / 13.7; // Submerged share m / (rho V).
        Assert.Equal(floating, end.Position.Z, 2e-3);
        Assert.Equal(13.5 / 13.7, last.SubmergedShare, 2e-3);
    }

    [Fact]
    public void InvalidInput_IsRefused()
    {
        var plant = new VehiclePlant(Copter());
        Assert.Throws<ArgumentOutOfRangeException>(() => plant.Step(At(), Vec3.Zero, Vec3.Zero, 0, new(), out _));
        Assert.Throws<InvalidOperationException>(() => plant.Step(At(x: double.NaN), Vec3.Zero, Vec3.Zero, 0.05, new(), out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VehiclePlant(Copter(0)));
    }
}

using Hydronom.Core.Domain;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class EnergySupplyTests
{
    private const double Dt = 0.05;
    private static readonly FleetDeckSpec Spec = new(2.6, 2.4, 0.55, 0.7, 150, 1.5, 400, 0.88);

    [Fact]
    public void Nothing_is_gained_or_lost_between_the_two_batteries_but_heat()
    {
        double source = 500, stored = 100, heat = 0;
        for (double t = 0; t < 1800; t += Dt)
        {
            var e = EnergyTransfer.Step(400, 0.88, source, stored, 266, Dt);
            (source, stored, heat) = (source - e.FromWh, stored + e.ToWh, heat + e.HeatWh);
        }
        Assert.Equal(600, source + stored + heat, 6);
        // Half an hour at 352 W is 176 Wh, more than fits; near the end it goes in slower and slower.
        Assert.InRange(stored, 250, 266);
        Assert.Equal((stored - 100) / 0.88, 500 - source, 6);
    }

    [Theory]
    [InlineData(400, 0.88, 0, 100)]     // empty source
    [InlineData(400, 0.88, 100, 266)]   // full battery
    [InlineData(0, 0.88, 100, 100)]
    [InlineData(400, 0, 100, 100)]
    [InlineData(400, 1.2, 100, 100)]    // more out than in does not exist
    [InlineData(double.NaN, 0.88, 100, 100)]
    public void No_energy_comes_from_nowhere(double power, double efficiency, double source, double stored) =>
        Assert.Equal(default, EnergyTransfer.Step(power, efficiency, source, stored, 266, Dt));

    [Fact]
    public void Power_never_passes_the_limit_and_the_source_is_never_drawn_below_zero()
    {
        var e = EnergyTransfer.Step(400, 0.88, 1000, 10, 266, Dt);
        Assert.Equal(400 * Dt / 3600, e.FromWh, 9);
        var last = EnergyTransfer.Step(400, 0.88, 0.001, 10, 266, Dt);
        Assert.True(last.FromWh <= 0.001 + 1e-12);
    }

    private sealed class Rig
    {
        public readonly DeckDock Dock = new("boat", "air", Spec, 0.3625, 0.36, Vec3.Zero);
        public double T, Boat = 1000, Air = 80;
        public Vec3 Offset = new(0.1, 0.05, 0);
        public Vec3 Motion = Vec3.Zero;

        public void Run(double seconds, int feet, string[] boat, string[] air)
        {
            for (double end = T + seconds; T < end - 1e-9; T += Dt)
            {
                Dock.Move(new(new(T * 0.5, 0, 0), new(0.5, 0, 0), Orientation.Zero), Dt);
                var e = Dock.Work(T, Dt, new(Dock.Deck.CenterM + Offset, new Vec3(0.5, 0, 0) + Motion, Orientation.Zero), feet, boat, air, Boat, Air, 266);
                (Boat, Air) = (Boat - e.FromWh, Air + e.ToWh);
            }
        }
    }

    [Fact]
    public void Clamps_close_only_on_four_feet_at_rest_and_after_their_time()
    {
        var r = new Rig();
        r.Run(5, 0, ["deck-open", "clamp"], []);
        Assert.False(r.Dock.Clamped);
        r.Run(5, 3, ["clamp"], []);
        Assert.False(r.Dock.Clamped);
        r.Motion = new(0.4, 0, 0);
        r.Run(5, 4, ["clamp"], []);
        Assert.False(r.Dock.Clamped);
        r.Motion = Vec3.Zero;
        r.Run(1, 4, ["clamp"], []);
        Assert.False(r.Dock.Clamped);
        r.Run(1, 4, ["clamp"], []);
        Assert.True(r.Dock.Clamped);
        Assert.True(r.Dock.Stands);
        Assert.Equal(["Contact", "Clamped"], r.Dock.Events.Select(e => e.Kind));
    }

    [Fact]
    public void Current_needs_closed_clamps_and_the_order_of_both()
    {
        var r = new Rig();
        r.Run(10, 4, ["charge"], ["charge"]);
        Assert.Equal(80, r.Air);
        r.Run(3, 4, ["clamp"], []);
        r.Run(10, 4, ["charge"], []);
        r.Run(10, 4, [], ["charge"]);
        Assert.Equal(80, r.Air);
        r.Run(360, 4, ["charge"], ["charge"]);
        Assert.Equal(80 + 35.2, r.Air, 1);
        Assert.Equal(1000 - 40, r.Boat, 1);
        Assert.Equal(r.Dock.FromWh, r.Dock.ToWh + r.Dock.HeatWh, 6);
        Assert.True(r.Dock.Charges);
        // The link is gone, the boat hears nothing and takes its order back: the current ends at once.
        double before = r.Air;
        r.Run(10, 4, [], ["charge"]);
        Assert.Equal(before, r.Air);
        Assert.True(r.Dock.Clamped);
        Assert.Equal(["Contact", "Clamped", "ChargeBegin", "ChargeEnd"], r.Dock.Events.Select(e => e.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Either_side_can_open_the_clamps(bool byBoat)
    {
        var r = new Rig();
        r.Run(3, 4, ["clamp"], []);
        Assert.True(r.Dock.Clamped);
        r.Run(2, 4, byBoat ? ["release"] : [], byBoat ? [] : ["release"]);
        Assert.False(r.Dock.Clamped);
        Assert.Equal(byBoat ? "by the boat" : "by the aircraft", r.Dock.Events[^1].Note);
        r.Run(1, 0, [], []);
        Assert.False(r.Dock.Stands);
        Assert.Equal("Left", r.Dock.Events[^1].Kind);
    }

    [Fact]
    public void Way_to_the_edge_counts_from_the_outermost_foot()
    {
        var r = new Rig { Offset = new(0.5, 0, 0) };
        r.Run(1, 4, [], []);
        Assert.Equal(1.3 - 0.5 - 0.3625, r.Dock.Events[0].EdgeM, 2);
        var beyond = new Rig { Offset = new(0, 1.1, 0) };
        beyond.Run(1, 2, [], []);
        Assert.True(beyond.Dock.Events[0].EdgeM < 0);
    }
}

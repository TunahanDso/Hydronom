using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class TourPlannerTests
{
    private static readonly TourVehicle Diver = new(new(0, 0, 0), 0, 0.7, 105, 1000, new(0, -200, 0), double.PositiveInfinity);
    private static TourStop At(string id, double x, double y, double ready = 0, double worth = 1) => new(id, new(x, y, 0), 150, ready, worth);

    [Fact]
    public void Far_place_on_the_way_is_not_left_to_the_end()
    {
        // Nearest first goes A, B, C and then all the way back to N. The whole way begins with N.
        TourStop[] stops = [At("A", 0, -40), At("B", 0, -90), At("C", 0, -140), At("N", 0, 60)];
        var plan = TourPlanner.Plan(Diver, stops)!;
        Assert.Equal(["N", "A", "B", "C"], plan.Order);
        Assert.Equal((60 + 260) / 0.7 + 4 * 150, plan.HomeS, 6);
    }

    [Fact]
    public void Answer_is_the_best_of_all_orders()
    {
        var r = new Random(5);
        for (int run = 0; run < 40; run++)
        {
            var stops = Enumerable.Range(0, 6).Select(i => At($"{i}", r.Next(-200, 200), r.Next(-200, 200), i == 0 ? 0 : r.Next(0, 900))).ToArray();
            double best = Orders(stops).Min(o =>
            {
                var (t, p) = (0.0, Diver.From);
                foreach (var s in o) (t, p) = (Math.Max(t + (s.At - p).Length / 0.7, s.ReadyS) + 150, s.At);
                return t + (Diver.Home - p).Length / 0.7;
            });
            Assert.Equal(best, TourPlanner.Plan(Diver, stops, false)!.HomeS, 6);
        }
    }

    private static IEnumerable<TourStop[]> Orders(TourStop[] s) =>
        s.Length == 1 ? [s] : s.SelectMany(x => Orders([.. s.Where(y => y != x)]).Select(rest => (TourStop[])[x, .. rest]));

    [Fact]
    public void With_little_energy_or_time_the_most_places_win_and_the_rest_is_named()
    {
        TourStop[] stops = [At("far", 0, 250), At("a", 20, -60), At("b", -20, -120)];
        var all = TourPlanner.Plan(Diver, stops)!;
        Assert.Empty(all.Skipped);
        var poor = TourPlanner.Plan(Diver with { EnergyWh = all.EnergyWh * 0.8 }, stops)!;
        Assert.Equal(["far"], poor.Skipped);
        Assert.True(poor.EnergyWh <= all.EnergyWh * 0.8);
        Assert.Equal(["far"], TourPlanner.Plan(Diver with { HomeByS = all.HomeS - 1 }, stops)!.Skipped);
        Assert.Null(TourPlanner.Plan(Diver with { EnergyWh = 1 }, stops));
    }

    [Fact]
    public void Place_that_is_not_checked_yet_shapes_the_way_but_is_never_the_first()
    {
        TourStop[] stops = [At("south", 0, -60), At("north", 0, 50), At("?later", 0, 80, 1, 0.65)];
        Assert.Equal("north", TourPlanner.Plan(Diver, stops)!.Order[0]);
        Assert.Null(TourPlanner.Plan(Diver, [At("?only", 0, 10, 1)]));
    }

    [Fact]
    public void Many_places_are_planned_within_the_time_of_a_step()
    {
        var r = new Random(1);
        var stops = Enumerable.Range(0, 30).Select(i => At($"{i}", r.Next(-200, 200), r.Next(-200, 200))).ToArray();
        TourPlanner.Plan(Diver, stops);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var plan = TourPlanner.Plan(Diver, stops)!;
        Assert.Equal((TourPlanner.MostStops, 30 - TourPlanner.MostStops), (plan.Order.Length, plan.Skipped.Length));
        Assert.True(watch.ElapsedMilliseconds < 250, $"{watch.ElapsedMilliseconds} ms");
    }

    /// <summary>A boat that needs 140 W on the average, 45 W more towards the south, and noise as a sea gives it.</summary>
    private static VehicleEnergyModel Sailed(int seed, double seconds, Func<double, double> courseRad)
    {
        var r = new Random(seed);
        var m = new VehicleEnergyModel(130, 36, 1.6);
        for (int t = 0; t < seconds; t++)
        {
            var (uy, ux) = Math.SinCos(courseRad(t));
            m.Learn(1, 140 - 45 * uy + 40 * (r.NextDouble() - 0.5), 1.55, true, ux, uy);
        }
        return m;
    }

    [Fact]
    public void Way_home_against_the_current_is_forecast_dearer_than_with_it()
    {
        for (int seed = 1; seed <= 10; seed++)
        {
            var m = Sailed(seed, 900, t => t / 60);
            double truth = 185 * 500 / 1.55 / 3600, south = m.Cautious(500, 0, -500, 0).EnergyWh, north = m.Cautious(500, 0, 500, 0).EnergyWh;
            Assert.InRange(south, truth, truth * 1.25);
            Assert.True(north < south);
            Assert.True(north >= 130 * 500 / 1.6 / 3600); // Never less than the profile says.
        }
    }

    [Fact]
    public void A_few_short_legs_do_not_make_the_long_way_home_look_longer()
    {
        var m = new VehicleEnergyModel(60, 12, 0.8);
        for (int i = 0; i < 1200; i++) m.Learn(1, 100, 0.7, true, i % 2 == 0 ? 1 : -1, 0);
        double before = m.Cautious(400, 0, -400, 0).Seconds;
        // Two minutes of starting and stopping.
        for (int i = 0; i < 120; i++) m.Learn(1, 100, 0.4, true, 1, 0);
        Assert.InRange(m.Cautious(400, 0, -400, 0).Seconds / before, 1.0, 1.06);
        Assert.True(m.MeasuredSpeedMps < 0.55);
    }

    [Fact]
    public void Direction_that_was_never_sailed_stays_uncertain()
    {
        var m = Sailed(3, 900, _ => Math.PI / 2); // Always north, with the current.
        double truth = 185 * 500 / 1.55 / 3600;
        Assert.True(m.Cautious(500, 0, -500, 0).EnergyWh > 0.95 * truth, $"{m.Cautious(500, 0, -500, 0).EnergyWh} of {truth}");
        // Before any motion the profile and its doubt are all there is.
        Assert.InRange(new VehicleEnergyModel(130, 36, 1.6).Cautious(500, 0, -500, 0).EnergyWh, 130 * 500 / 1.6 / 3600 * 1.2, 130 * 500 / 1.6 / 3600 * 2);
    }

    [Fact]
    public void Forecast_is_careful_but_does_not_refuse_what_is_possible()
    {
        // Hard-environment seed 4: after half an hour in all directions and a long leg in one, the last mark was refused for 45 Wh. It costs 28.
        for (int seed = 1; seed <= 10; seed++)
        {
            var m = Sailed(seed, 1800, t => t < 1500 ? t / 200.0 : -2.2);
            double truth = 140 * 1000 / 1.55 / 3600, said = m.Cautious(1000, 0, 0, 0).EnergyWh;
            Assert.InRange(said, truth, truth * 1.12);
        }
    }
}

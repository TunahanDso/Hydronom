using Hydronom.Simulation.Basin;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class BasinWeatherTests
{
    private static BasinSpec Spec => new(1, "test", 7, 0, 0.4, 1.0);

    [Fact]
    public void Rain_fills_the_soil_takes_grip_and_shortens_the_sight()
    {
        BasinWeather dry = new(Spec), wet = new(Spec);
        wet.Add("Rain", 0, 7200, 20);
        var (d, w) = (dry.At(3600), wet.At(3600));
        Assert.True(w.SoilWater > d.SoilWater + 0.1);
        Assert.True(w.VisibilityM < d.VisibilityM);
        Assert.True(w.RiseM > d.RiseM);
        Assert.True(w.WaterVisibilityM < d.WaterVisibilityM);
        var (before, after) = (BasinWeather.Tyre(BasinCover.Field, d.SoilWater, d.RainMmPerHour), BasinWeather.Tyre(BasinCover.Field, w.SoilWater, w.RainMmPerHour));
        Assert.True(after.Grip < before.Grip && after.Rolling > before.Rolling);
    }

    [Fact]
    public void Heavy_rain_shortens_the_sight_as_measured()
    {
        // Atlas (1953): 0.365 R^0.63 per kilometer. 25 mm/h leaves about 1.4 km.
        var w = new BasinWeather(Spec with { RainMmPerHour = 25, FogVisibilityM = 1e6 });
        Assert.InRange(w.At(0).VisibilityM, 1300, 1500);
    }

    [Fact]
    public void A_flood_wave_raises_the_water_and_goes_again()
    {
        var w = new BasinWeather(Spec);
        w.Add("Flood", 600, 3000, 0.8);
        double before = w.At(500).RiseM, top = w.At(2400).RiseM, gone = w.At(8000).RiseM;
        Assert.InRange(before, -0.05, 0.05);
        Assert.InRange(top, 1.0, 2.6);
        Assert.InRange(gone, -0.1, 0.2);
    }

    [Theory]
    [InlineData(12, 58.5, 180)]
    [InlineData(0, -39.5, 0)]
    public void The_sun_stands_where_its_formula_puts_it(double hour, double up, double round)
    {
        var (e, a) = BasinWeather.Sun(hour);
        Assert.Equal(up, e, 1);
        Assert.InRange(Math.Min(Math.Abs(a - round), 360 - Math.Abs(a - round)), 0, 0.01);
    }

    [Fact]
    public void How_often_the_state_is_asked_for_does_not_change_it()
    {
        BasinWeather often = new(Spec with { RainMmPerHour = 8 }), once = new(Spec with { RainMmPerHour = 8 });
        for (double t = 0; t < 1800; t += 0.05) often.At(t);
        Assert.Equal(once.At(1800), often.At(1800));
    }
}

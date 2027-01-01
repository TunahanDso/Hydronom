using Hydronom.Core.Control;
using Xunit;

namespace Hydronom.Core.Tests.Control;

public sealed class GuardHeightTests
{
    /// <summary>The aircraft gives a little way at each step, as in the storm of D-storm-s26. What it lost must not become the height it is told to keep.</summary>
    [Fact]
    public void What_the_aircraft_sinks_under_a_guard_is_not_its_new_height()
    {
        var guard = new GuardHeight();
        double z = 3.9, now = 100;
        for (int k = 0; k < 400; k++, now += 0.05)
        {
            double order = guard.Keep(now, z, climbs: true);
            Assert.Equal(3.9 + GuardHeight.ClimbM, order, 9);
            z -= 0.01;
        }
    }

    [Fact]
    public void A_later_way_out_begins_from_the_height_of_that_time()
    {
        var guard = new GuardHeight();
        Assert.Equal(20, guard.Keep(10, 20, climbs: false));
        Assert.Equal(20, guard.Keep(14, 18, climbs: false)); // A short gap is the same way out.
        Assert.Equal(40, guard.Keep(30, 40, climbs: false));
    }
}

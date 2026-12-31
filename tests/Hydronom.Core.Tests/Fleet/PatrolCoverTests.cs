using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class PatrolCoverTests
{
    [Fact]
    public void One_picture_is_not_enough_and_what_no_camera_saw_is_named()
    {
        var c = new PatrolCover(100, 50, 200, 100);
        double West(double x, double y) => x < 100 ? 0.4 : 0;
        c.Frame(West);
        Assert.Equal(0, c.Coverage);
        for (int k = 0; k < 6; k++) c.Frame(West);
        Assert.Equal(0.5, c.Coverage, 9);
        var r = c.Result();
        Assert.Equal("0.5", r["coverage"]);
        Assert.Equal("150,50,100,100", r["gap"]);
    }

    [Fact]
    public void A_place_that_is_given_up_is_no_goal_any_more_but_does_not_count_as_seen()
    {
        var c = new PatrolCover(0, 0, 40, 40);
        for (int i = 0; i < c.Count; i++) c.Give(i);
        Assert.DoesNotContain(Enumerable.Range(0, c.Count), c.Open);
        Assert.Equal(0, c.Coverage);
        for (int k = 0; k < 8; k++) c.Frame((_, _) => 0.5);
        Assert.Equal(1, c.Coverage);
        Assert.False(c.Result().ContainsKey("gap"));
    }
}

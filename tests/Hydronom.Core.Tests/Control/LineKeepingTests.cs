using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Xunit;

namespace Hydronom.Core.Tests.Control;

public class LineKeepingTests
{
    /// <summary>In the pilot campaign a compass that was 2.2 degrees wrong led the vehicle three meters beside the middle of a bridge of 180 m, and then into the river.</summary>
    [Theory]
    [InlineData(2.2, 0)]
    [InlineData(-2.2, 0)]
    [InlineData(2.2, 2.5)]
    [InlineData(0, -2.5)]
    public void A_wrong_compass_does_not_lead_off_the_line(double compassDeg, double besideM)
    {
        Vec3 from = new(0, 0, 0), to = new(180, 0, 0);
        double Far(bool keeps)
        {
            double x = 0, y = besideM, worst = 0;
            while (x < 170)
            {
                double heading = keeps ? LineKeeping.HeadingDeg(from, to, new(x, y, 0), 8)!.Value : Math.Atan2(-y, 180 - x) * 180 / Math.PI;
                double yaw = (heading + compassDeg) * Math.PI / 180;
                x += 0.1 * Math.Cos(yaw);
                y += 0.1 * Math.Sin(yaw);
                if (x > 40) worst = Math.Max(worst, Math.Abs(y));
            }
            return worst;
        }
        Assert.True(Far(true) < 0.4, $"{Far(true):F2} m");
        Assert.True(Far(false) > 1.5, $"{Far(false):F2} m");
    }

    [Fact]
    public void Nothing_to_steer_for_without_a_line_or_at_its_end()
    {
        Assert.Null(LineKeeping.HeadingDeg(new(1, 1, 0), new(1, 1, 0), new(0, 0, 0), 8));
        Assert.Null(LineKeeping.HeadingDeg(new(0, 0, 0), new(20, 0, 0), new(20, 0.1, 0), 8));
        Assert.Equal(180, Math.Abs(LineKeeping.HeadingDeg(new(0, 0, 0), new(20, 0, 0), new(24, 0, 0), 8)!.Value), 6);
    }
}

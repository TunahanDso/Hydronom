using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Models;
using Xunit;

namespace Hydronom.Core.Tests.Planning;

public sealed class TrajectorySpeedTests
{
    /// <summary>A plan for 10 m/s that arrives at the control as 6 m/s makes every forecast of time and energy wrong.</summary>
    [Theory]
    [InlineData(1.2)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(14)]
    [InlineData(28)]
    [InlineData(-4)]
    public void Planned_speed_reaches_the_control_unchanged(double mps) =>
        Assert.Equal(mps, new TrajectoryPoint { Position = new Vec3(10, 0, 0), DesiredSpeedMps = mps }.Sanitized().DesiredSpeedMps);

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(1e6, 60)]
    public void Nonsense_is_still_stopped(double mps, double expected) =>
        Assert.Equal(expected, new TrajectoryPoint { DesiredSpeedMps = mps }.Sanitized().DesiredSpeedMps);
}

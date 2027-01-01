using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public class StreamLineTests
{
    private static readonly Vec3[] Line = [new(0, 0, 0), new(100, 0, 0), new(100, 50, 0)];

    [Theory]
    [InlineData(20, 5, 30, 50, 5)]   // Along the line, and as far beside it as before.
    [InlineData(90, 0, 30, 100, 20)] // Around the bend.
    [InlineData(100, 40, 30, 100, 70)] // Beyond the end.
    [InlineData(20, 5, 0, 20, 5)]
    public void The_river_carries_on_along_its_line(double x, double y, double meters, double toX, double toY)
    {
        var to = StreamLine.Carry(Line, new(x, y, 7), meters);
        Assert.Equal((toX, toY, 7), (Math.Round(to.X, 6), Math.Round(to.Y, 6), to.Z));
    }

    [Fact]
    public void Without_a_line_nobody_is_moved() => Assert.Equal(new Vec3(3, 4, 0), StreamLine.Carry([], new(3, 4, 0), 50));
}

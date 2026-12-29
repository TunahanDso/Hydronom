using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Sensors.Sim;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.Sensors.Backends.Sim;
using Xunit;

namespace Hydronom.Runtime.Tests.Sensors;

public sealed class CompassErrorTests
{
    private static async Task<double[]> Headings(SimSurroundings? surroundings, double yawDeg = 40, int n = 200)
    {
        var truth = new PhysicsTruthProvider("compass");
        var clock = new DeterministicSimulationClock(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(50));
        var imu = new SimImuSensor(new SimImuSensorOptions { RandomSeed = 5, Surroundings = surroundings }, new SimSensorClock(clock), truth);
        await imu.OpenAsync();
        var read = new double[n];
        for (int i = 0; i < n; i++)
        {
            clock.Step();
            truth.Publish(new PhysicsTruthState("v", clock.UtcNow, Vec3.Zero, Vec3.Zero, Vec3.Zero, new Orientation(0, 0, yawDeg), Vec3.Zero, Vec3.Zero, PhysicsLoads.Zero, "test", "map", "test"));
            read[i] = Assert.IsType<ImuSampleData>((await imu.ReadAsync())!.Value.Data).YawDeg!.Value;
        }
        return read;
    }

    [Fact]
    public async Task Compass_of_a_simulated_vehicle_has_a_constant_error_and_noise_that_only_its_surroundings_know()
    {
        Assert.All(await Headings(null), y => Assert.Equal(40, y, 9)); // Without surroundings nothing changes for other users of the sensor.
        double[] read = await Headings(new SimSurroundings(-10) { HeadingBiasDeg = 1.2, HeadingNoiseDeg = 0.15 });
        Assert.InRange(read.Average(), 41.1, 41.3);
        Assert.InRange(Math.Sqrt(read.Average(y => Math.Pow(y - read.Average(), 2))), 0.1, 0.2);
        Assert.All(await Headings(new SimSurroundings(-10) { HeadingBiasDeg = 2 }, 359), y => Assert.Equal(1, y, 6));
    }
}

using Hydronom.Core.Domain;
using Hydronom.Runtime.Actuators;
using ThrusterDesc = Hydronom.Runtime.Actuators.ThrusterDesc;
using Xunit;

namespace Hydronom.Runtime.Tests.Execution;

public sealed class SimulatedDrivesTests
{
    private static readonly Thruster[] Pair =
    [
        new(new ThrusterDesc("port", 0, new(-0.58, 0.26, 0), new(1, 0, 0), CanReverse: true)),
        new(new ThrusterDesc("starboard", 1, new(-0.58, -0.26, 0), new(1, 0, 0), CanReverse: true))
    ];

    [Fact]
    public void What_the_vehicle_believes_about_its_drives_changes_nothing_in_the_physics()
    {
        var d = new SimulatedDrives();
        // The allocation orders 30 N and 20 N, counts on 40 % and 50 % of them, and reports 22 N.
        var (force, torque) = d.Apply(Pair, [30, 20], new(22, 0, 0), Vec3.Zero, 0.05, assumesLoss: true);
        Assert.Equal((50, 0.26 * (20 - 30)), (force.X, Math.Round(torque.Z, 9)));
    }

    [Fact]
    public void Weak_stuck_and_slow_drives_give_what_their_fault_leaves()
    {
        var d = new SimulatedDrives();
        double Surge(params double[] order) => d.Apply(Pair, order, new(order[0] + order[1], 0, 0), Vec3.Zero, 0.05).Force.X;
        Assert.Equal(30, Surge(20, 10));
        d.Set(0, 0.25, false, null, 0);
        Assert.Equal(15, Surge(20, 10));
        d.Set(0, 1, true, null, 0); // Keeps what it gave before the first fault.
        Assert.Equal(30, Surge(-5, 10));
        d.Set(0, 1, true, 14, 0);
        Assert.Equal(24, Surge(0, 10));
        d.Clear(0);
        Assert.Equal(12, Surge(2, 10));
        d.Set(1, 1, false, null, 0.1);
        Assert.Equal(12, Surge(2, 25)); // 0.1 s later the order arrives.
        Assert.Equal(12, Surge(2, 25));
        Assert.Equal(27, Surge(2, 25));
    }
}

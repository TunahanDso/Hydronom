using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Xunit;
using RuntimeThrusterDesc = Hydronom.Runtime.Actuators.ThrusterDesc;

namespace Hydronom.Runtime.Tests;

/// <summary>A command goes stale on the clock that moves the vehicle: a stalled computer must not change a simulation, and a stalled operation must still stop.</summary>
public sealed class ActuatorWatchdogClockTests
{
    private static readonly DecisionCommand Forward = new(fx: 5, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0);

    [Fact]
    public async Task SimulatedClock_StallKeepsTheThrust_AndSimulatedSilenceCutsIt()
    {
        var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
        using var manager = Manager(clock);
        Drive(manager, () => clock.Step());
        var driven = manager.ReadHostOutput().State.LinearForce;
        Assert.True(driven.X > 0, $"{driven}");

        await Task.Delay(700);
        Assert.Equal(driven, manager.ReadHostOutput().State.LinearForce);

        for (int i = 0; i < 6; i++) clock.Step();
        await Until(() => manager.ReadHostOutput().Report.Reason == "WATCHDOG");
        Assert.Equal(Vec3.Zero, manager.ReadHostOutput().State.LinearForce);
    }

    [Fact]
    public async Task RealClock_SilenceStillCutsTheThrust()
    {
        using var manager = Manager(SystemTimeSource.Shared);
        Drive(manager, () => Thread.Sleep(5));
        await Until(() => manager.ReadHostOutput().Report.Reason == "WATCHDOG");
        Assert.Equal(Vec3.Zero, manager.ReadHostOutput().State.LinearForce);
    }

    private static ActuatorManager Manager(ITimeSource clock) =>
        new([new RuntimeThrusterDesc("T0", 0, new Vec3(0, 0, 0), new Vec3(1, 0, 0))], null, clock);

    private static void Drive(ActuatorManager manager, Action step)
    {
        for (int i = 0; i < 5; i++) { step(); manager.Apply(Forward); }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}

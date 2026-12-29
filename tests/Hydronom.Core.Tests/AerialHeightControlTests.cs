using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules.Control;
using Hydronom.Core.Planning.Models;
using Hydronom.Core.Planning.Planners;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>A flying vehicle must come to rest at its height. The damping used to be fixed for a boat, so an 8.5 kg VTOL overshot 5 m by 2.6 m.</summary>
public sealed class AerialHeightControlTests
{
    [Theory]
    [InlineData(1.5, 40.0, 0.0, 5.0)]
    [InlineData(8.5, 170.0, 0.0, 5.0)]
    [InlineData(8.5, 170.0, 8.0, 2.0)]
    [InlineData(20.0, 320.0, 0.0, 12.0)]
    public void HeightStep_SettlesWithoutOvershoot(double massKg, double maxLiftN, double from, double to)
    {
        var control = new PlatformControlModule();
        double hover = AerialFlightPhysics.ComputeHoverThrustN(massKg);
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with { HoverGravityTrimN = hover, MaxPositiveHeaveN = maxLiftN });
        var intent = new ControlIntent(ControlIntentKind.HoldPosition, new Vec3(0, 0, to), 0, 0, to, 0, true, true, false, 0, "test");
        double z = from, v = 0, thrust = from > 0 ? hover : 0, beyond = 0;
        const double dt = 0.02, driveLagS = 0.1;
        for (int i = 0; i < 1500; i++)
        {
            var state = VehicleState.Zero with { Position = new Vec3(0, 0, z), LinearVelocity = new Vec3(0, 0, v) };
            double wanted = control.Update(intent, state, dt).Command.Fz;
            thrust += (Math.Clamp(wanted, 0, maxLiftN) - thrust) * dt / driveLagS;
            v += (thrust - hover - AerialFlightPhysics.MinFuselageLinearDragZ * v) / massKg * dt;
            z += v * dt;
            if (z < 0) (z, v) = (0, Math.Max(0, v)); // Ground.
            beyond = Math.Max(beyond, to > from ? z - to : to - z);
        }
        Assert.InRange(z, to - 0.1, to + 0.1);
        Assert.InRange(Math.Abs(v), 0, 0.05);
        Assert.InRange(beyond, 0, 0.35);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.005)]
    public void VehicleAtItsTarget_KeepsAPlanAndItsHeading(double offset)
    {
        var context = new PlanningContext
        {
            VehicleState = VehicleState.Zero with { Position = new Vec3(3, 4, 5 + offset), Orientation = new Orientation(0, 0, 70) },
            Goal = new PlanningGoal { GoalId = "g", PreferredMode = PlanningMode.Hold, TargetPosition = new Vec3(3, 4, 5) }
        };
        var path = new DirectGlobalPlanner().PlanGlobal(context);
        var plan = new SimpleTrajectoryGenerator().GenerateTrajectory(context, new CorridorLocalPlanner().RefineLocal(context, path)).Sanitized();
        Assert.True(plan.IsValid);
        Assert.NotNull(plan.LookAheadPoint);
        Assert.Equal(70, path.Points[^1].PreferredHeadingDeg, 6);
    }
}

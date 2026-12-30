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

    /// <summary>A flying vehicle that cannot push backwards used to pass its target at 0.7 m/s and drift 5 m on.</summary>
    [Theory]
    [InlineData(8.5, 1.5, 0.88, 1.14, 8.0, 0.0)]
    [InlineData(8.5, 1.5, 0.88, 1.14, 0.0, 8.0)]
    [InlineData(3.0, 1.5, 0.10, 0.30, -6.0, 5.0)]
    [InlineData(20.0, 4.0, 2.50, 3.00, 15.0, -5.0)]
    public void FlightToAPoint_WithoutReverseThrust_StopsThere(double massKg, double dragN, double inertia, double yawNm, double x, double y)
    {
        var control = new PlatformControlModule();
        double hover = AerialFlightPhysics.ComputeHoverThrustN(massKg);
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with
            { HoverGravityTrimN = hover, MaxPositiveHeaveN = 2 * hover, AirSurgeDragNPerMps = dragN, AirYawInertiaKgM2 = inertia });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
            { PositiveSurgeAuthority = 40, PositiveYawAuthority = yawNm, NegativeYawAuthority = yawNm, CanGenerateYawMoment = true, YawConfidence = 0.05 });
        double px = 0, py = 0, vx = 0, vy = 0, yaw = 0, rate = 0, nearest = double.MaxValue, after = 0;
        const double dt = 0.02;
        for (int i = 0; i < 6000; i++)
        {
            double distance = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py)), c = Math.Cos(yaw), s = Math.Sin(yaw);
            nearest = Math.Min(nearest, distance);
            if (nearest < 0.5) after = Math.Max(after, distance);
            double heading = distance < 0.3 ? yaw * 180 / Math.PI : Math.Atan2(y - py, x - px) * 180 / Math.PI;
            var state = VehicleState.Zero with { Position = new Vec3(px, py, 5), LinearVelocity = new Vec3(vx, vy, 0),
                Orientation = new Orientation(0, 0, yaw * 180 / Math.PI), AngularVelocity = new Vec3(0, 0, rate * 180 / Math.PI) };
            var command = control.Update(new ControlIntent(ControlIntentKind.Navigate, new Vec3(x, y, 5), heading, 1.5, 5, 0, true, true, false, 0, "test")
                { DistanceToStopM = distance }, state, dt).Command;
            Assert.InRange(command.Fx, 0, 40); // It has no reverse thrust, so none may be asked for.
            Assert.InRange(Math.Abs(command.Tz), 0, yawNm + 1e-9);
            double forward = vx * c + vy * s, sideways = -vx * s + vy * c;
            double ax = (command.Fx - dragN * forward) / massKg, ay = -2 * dragN * sideways / massKg;
            (vx, vy) = (vx + (ax * c - ay * s) * dt, vy + (ax * s + ay * c) * dt);
            (px, py) = (px + vx * dt, py + vy * dt);
            rate += command.Tz / inertia * dt;
            yaw = Math.IEEERemainder(yaw + rate * dt, 2 * Math.PI);
        }
        Assert.InRange(nearest, 0, 0.5);
        Assert.InRange(after, 0, 0.8);
        Assert.InRange(Math.Sqrt(vx * vx + vy * vy), 0, 0.1);
        Assert.InRange(Math.Abs(rate), 0, 0.05);
    }

    /// <summary>Only the order to touch down takes the thrust ahead away close to the ground. A way at the height of the ground is flown.</summary>
    [Theory]
    [InlineData(0.0, 0.3, true)]
    [InlineData(-0.4, 2.0, true)]
    [InlineData(-0.4, 0.3, false)]
    public void Near_the_ground_only_a_touchdown_gives_up_the_way_ahead(double wantedHeight, double height, bool pushes)
    {
        var control = new PlatformControlModule();
        double hover = AerialFlightPhysics.ComputeHoverThrustN(8.5);
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with { HoverGravityTrimN = hover, MaxPositiveHeaveN = 2 * hover, AirSurgeDragNPerMps = 1.5, AirYawInertiaKgM2 = 0.88 });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
            { PositiveSurgeAuthority = 40, PositiveYawAuthority = 1.14, NegativeYawAuthority = 1.14, CanGenerateYawMoment = true, YawConfidence = 0.05 });
        var command = control.Update(new ControlIntent(ControlIntentKind.Navigate, new Vec3(5, 0, wantedHeight), 0, 1.5, wantedHeight, 0, true, true, false, 0, "test") { DistanceToStopM = 5 },
            VehicleState.Zero with { Position = new Vec3(0, 0, height) }, 0.05).Command;
        Assert.Equal(pushes, command.Fx > 0.05);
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

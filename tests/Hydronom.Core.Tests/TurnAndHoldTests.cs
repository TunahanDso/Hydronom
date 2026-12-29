using System;
using System.Collections.Generic;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules.Control;
using Hydronom.Core.Planning.Planners;
using Hydronom.Core.World.Models;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>Turning beside obstacles and stopping at a point, from the mass, the drag and the thrust of the vehicle.</summary>
public sealed class TurnAndHoldTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    // A light twin-hull boat without reverse thrust: it turns by pushing on one side.
    private static readonly TurnModel Boat = new(16.5, 1.2, 4.0, 5.0, 6.2, 11.8, 12.0, 20.0, 1.5, 1.0);

    private static HydronomWorldObject Obstacle(string id, double x, double y, double vx = 0) =>
        new() { Id = id, Kind = "obstacle", X = x, Y = y, Radius = 1.0, VelocityX = vx, IsActive = true, IsBlocking = true };

    private static VehicleState At(double x, double y, double yawDeg = 0, double speed = 0) => VehicleState.Zero with
    {
        Position = new Vec3(x, y, 0),
        Orientation = new Orientation(0, 0, yawDeg),
        LinearVelocity = new Vec3(speed * Math.Cos(yawDeg * Math.PI / 180), speed * Math.Sin(yawDeg * Math.PI / 180), 0)
    };

    private static Vec3? Entry(IReadOnlyList<HydronomWorldObject> objects) =>
        WaypointApproach.EntryPoint(At(0, 0), new Vec3(16, 0, 0), new Vec3(16, 8, 0), 1.0, Boat, 0.5, 0.7, 1.25, objects, Now);

    [Fact]
    public void WaypointWithRoomToTurn_IsEnteredDirectly()
    {
        Assert.Null(Entry([]));
        Assert.Null(Entry([Obstacle("far", 5, 9)]));
    }

    [Fact]
    public void WaypointWithoutRoomToTurn_IsEnteredFromAnotherSide()
    {
        HydronomWorldObject[] objects = [Obstacle("a", 16, 3.2), Obstacle("b", 19, 0)];
        var entry = Assert.NotNull(Entry(objects));
        // The turn from there into the waypoint keeps its reserve.
        double heading = Math.Atan2(-entry.Y, 16 - entry.X) * 180 / Math.PI;
        var turn = Boat.Predict(At(entry.X, entry.Y, heading, 0.5), new Vec3(16, 0, 0), 0.5, 0.7, 1.0, objects, Now);
        Assert.True(turn is { Reached: true } && turn.ClearanceM >= ObstacleStopRule.ReserveM, $"entry {entry}, {turn}");
    }

    [Fact]
    public void MovingObstacle_GivesNoEntryPoint() => Assert.Null(Entry([Obstacle("a", 16, 3.2, 0.3), Obstacle("b", 19, 0, 0.3)]));

    [Fact]
    public void UnknownInertia_GivesNoPrediction() =>
        Assert.Null((Boat with { YawInertiaKgM2 = 0 }).PredictedClearanceM(At(0, 0), new Vec3(5, 5, 0), 0.5, 0.7, [], Now));

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.25)]
    [InlineData(3.0)]
    public void CoastingSpeed_IsTheOneThatStopsWithinTheWay(double wayM)
    {
        double v = ObstacleStopRule.CoastingSpeedMps(wayM, 16.5, 6.2, 11.8), x = 0;
        for (int i = 0; i < 200_000 && v > 1e-5; i++)
        {
            v -= (6.2 * v + 11.8 * v * v) / 16.5 * 0.0005;
            x += v * 0.0005;
        }
        Assert.InRange(x, wayM * 0.99, wayM * 1.01);
        Assert.Equal(double.PositiveInfinity, ObstacleStopRule.CoastingSpeedMps(wayM, 0, 0, 0));
    }

    /// <summary>The ground vehicle rolled 1 m past its target at 0.6 m/s with 4 N of brake force and then turned around to come back.</summary>
    [Theory]
    [InlineData(40.0, 2.0)]
    [InlineData(120.0, 0.0)]
    [InlineData(16.5, 6.2)]
    public void HeldPoint_IsNotPassed(double massKg, double linearDrag)
    {
        var control = new PlatformControlModule();
        control.SetDynamicsModel(ControlDynamicsAdaptation.Disabled with { SurgeMassKg = massKg, SurgeDragLinear = linearDrag });
        control.SetCapabilityProfile(VehicleCapabilityProfile.Unknown with
            { PositiveSurgeAuthority = 100, NegativeSurgeAuthority = 100, HasReverseAuthority = true, ReverseConfidence = 1, CanGenerateYawMoment = true });
        var intent = new ControlIntent(ControlIntentKind.HoldPosition, new Vec3(1.0, 0, 0), 0, 0, 0, 0, true, false, true, 0, "test");
        double x = 0, v = 0.6, farthest = 0;
        const double dt = 0.02;
        for (int i = 0; i < 3000; i++)
        {
            var state = VehicleState.Zero with { Position = new Vec3(x, 0, 0), LinearVelocity = new Vec3(v, 0, 0) };
            v += (control.Update(intent, state, dt).Command.Fx - linearDrag * v) / massKg * dt;
            x += v * dt;
            farthest = Math.Max(farthest, x);
        }
        Assert.InRange(farthest, 0.0, 1.1);
        Assert.InRange(x, 0.9, 1.1);
    }
}

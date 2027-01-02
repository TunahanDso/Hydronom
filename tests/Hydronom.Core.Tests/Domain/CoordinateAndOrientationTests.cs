using Hydronom.Core.Domain;
using Xunit;

namespace Hydronom.Core.Tests.Domain;

public sealed class CoordinateAndOrientationTests
{
    [Fact]
    public void Vec3_RightHandBasisAndAlgebra_AreAccurate()
    {
        var x = new Vec3(1, 0, 0);
        var y = new Vec3(0, 1, 0);
        var z = new Vec3(0, 0, 1);

        Assert.Equal(z, Vec3.Cross(x, y));
        Assert.Equal(0.0, Vec3.Dot(x, y), 12);
        Assert.Equal(1.0, Vec3.Dot(x, x), 12);

        var v = new Vec3(3, 4, 0);
        Assert.Equal(5.0, v.Length, 12);
        var unit = v.Normalize();
        Assert.Equal(1.0, unit.Length, 12);
        Assert.Equal(0.6, unit.X, 12);
        Assert.Equal(0.8, unit.Y, 12);

        Assert.Equal(Vec3.Zero, Vec3.Zero.Normalize());
        Assert.Equal(Vec3.Zero, v / 0.0);
    }

    [Fact]
    public void Orientation_Yaw90Deg_MapsForwardRightUpConsistently()
    {
        var yaw90 = new Orientation(rollDeg: 0.0, pitchDeg: 0.0, yawDeg: 90.0);

        AssertVecClose(new Vec3(0.0, 1.0, 0.0), yaw90.ForwardWorld, 1e-12);
        AssertVecClose(new Vec3(-1.0, 0.0, 0.0), yaw90.RightWorld, 1e-12);
        AssertVecClose(new Vec3(0.0, 0.0, 1.0), yaw90.UpWorld, 1e-12);
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(15.0, -22.5, 137.0)]
    [InlineData(-45.0, 30.0, -110.0)]
    [InlineData(179.0, 0.0, -179.0)]
    public void Orientation_BodyToWorldAndWorldToBody_AreExactInverses(double roll, double pitch, double yaw)
    {
        var orientation = new Orientation(roll, pitch, yaw);
        var qNorm = Math.Sqrt(
            orientation.Qw * orientation.Qw +
            orientation.Qx * orientation.Qx +
            orientation.Qy * orientation.Qy +
            orientation.Qz * orientation.Qz);
        Assert.Equal(1.0, qNorm, 12);

        var bodyVec = new Vec3(1.75, -0.8, 2.3);
        var worldVec = orientation.BodyToWorld(bodyVec);
        var roundTrip = orientation.WorldToBody(worldVec);

        Assert.Equal(bodyVec.Length, worldVec.Length, 12);
        AssertVecClose(bodyVec, roundTrip, 1e-12);
    }

    [Fact]
    public void Orientation_IntegrateBodyAngularVelocityRad_RotatesAccuratelyAndGuardsInvalidDt()
    {
        var start = Orientation.Zero;
        // 90 deg/s around Z for 1.0 s -> +90 deg yaw
        var rotated = start.IntegrateBodyAngularVelocityRad(new Vec3(0.0, 0.0, Math.PI / 2.0), 1.0);
        Assert.InRange(Math.Abs(rotated.YawDeg - 90.0), 0.0, 1e-9);

        var unchangedZeroDt = start.IntegrateBodyAngularVelocityRad(new Vec3(0.0, 0.0, 1.0), 0.0);
        Assert.Equal(start, unchangedZeroDt);

        var unchangedNaN = start.IntegrateBodyAngularVelocityRad(new Vec3(0.0, 0.0, 1.0), double.NaN);
        Assert.Equal(start, unchangedNaN);

        var corrupt = new Orientation { RollDeg = double.NaN, Qw = double.PositiveInfinity };
        Assert.False(corrupt.IsFinite);
        Assert.True(corrupt.Sanitized().IsFinite);
    }

    [Fact]
    public void VehicleState_DetectsNonFiniteValuesAndIntegratesSafely()
    {
        var corrupted = VehicleState.Zero with { Position = new Vec3(double.NaN, 0.0, 0.0) };
        Assert.False(corrupted.IsFinite);
        Assert.True(corrupted.Sanitized().IsFinite);

        var thrustState = VehicleState.Zero with { LinearForce = new Vec3(20.0, 0.0, 0.0) };
        var body = new RigidBodyProperties(MassKg: 10.0, InertiaBody: new Vec3(1, 1, 1), MaxLinearSpeed: 20.0, MaxAngularSpeedDeg: 360.0);
        var loads = new PhysicsLoads(ForceWorld: thrustState.LinearForce, TorqueBody: Vec3.Zero);

        // Invalid dt must produce no-step report and leave state unchanged.
        var noStep = thrustState.IntegrateWithReport(0.0, body, loads, out var noStepReport);
        Assert.False(noStepReport.WasIntegrated);
        Assert.Equal("INVALID_DT", noStepReport.Reason);
        Assert.Equal(thrustState, noStep);

        // A step longer than MaxTimeStep = 0.05 s runs as two pieces. Until P12 it was cut to 0.05 s, and half of the asked time was lost (E15-LIVE-ARAZI):
        // a = 20 / 10 = 2 m/s^2 for 0.1 s -> v = 0.2 m/s; semi-implicit Euler gives x = a h^2 (1 + 2) = 0.015 m, the exact way is 0.01 m.
        var stepped = thrustState.IntegrateWithReport(0.1, body, loads, out var report);
        Assert.True(report.WasIntegrated);
        Assert.Equal(0.1, report.DtUsed, 12);
        Assert.Equal(0.2, stepped.LinearVelocity.X, 12);
        Assert.Equal(0.015, stepped.Position.X, 12);

        // Marine drag must oppose velocity when force is cleared.
        var coasting = stepped.ClearForces().IntegrateMarine(
            dt: 0.1,
            mass: 10.0,
            inertia: new Vec3(1, 1, 1),
            linearDragBody: new Vec3(5.0, 5.0, 5.0),
            quadraticDragBody: new Vec3(2.0, 2.0, 2.0),
            angularLinearDragBody: new Vec3(1, 1, 1),
            angularQuadraticDragBody: new Vec3(1, 1, 1));
        Assert.True(coasting.IsFinite);
        Assert.True(coasting.LinearVelocity.X < stepped.LinearVelocity.X);
        Assert.True(coasting.LinearVelocity.X > 0.0);
    }

    private static void AssertVecClose(Vec3 expected, Vec3 actual, double tolerance)
    {
        Assert.True(Math.Abs(expected.X - actual.X) <= tolerance, $"X mismatch: expected {expected.X}, actual {actual.X}");
        Assert.True(Math.Abs(expected.Y - actual.Y) <= tolerance, $"Y mismatch: expected {expected.Y}, actual {actual.Y}");
        Assert.True(Math.Abs(expected.Z - actual.Z) <= tolerance, $"Z mismatch: expected {expected.Z}, actual {actual.Z}");
    }
}

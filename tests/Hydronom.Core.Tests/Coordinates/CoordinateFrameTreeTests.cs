using Hydronom.Core.Coordinates;
using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.State.Models;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Sensors;
using Xunit;

namespace Hydronom.Core.Tests.Coordinates;

public sealed class CoordinateFrameTreeTests
{
    private const double InverseRoundTripTol = 1e-12;
    private const double BodyToWorldAgreementTol = 1e-9;

    [Fact]
    public void IdentityTransform_PreservesPointsVectorsAndGroupIdentity()
    {
        var id = RigidTransform3D.Identity;
        Assert.True(id.IsValid);
        Assert.True(id.IsFinite);

        var p = new Vec3(3.25, -1.5, 4.75);
        AssertVecClose(p, id.TransformPoint(p), InverseRoundTripTol);
        AssertVecClose(p, id.TransformVector(p), InverseRoundTripTol);
        Assert.True(id.Inverse().IsApproximatelyEqual(id, InverseRoundTripTol, InverseRoundTripTol));

        var sample = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(1.2, -0.4, 0.8), 0.2, -0.3, 1.1);
        Assert.True((sample * id).IsApproximatelyEqual(sample, InverseRoundTripTol, InverseRoundTripTol));
        Assert.True((id * sample).IsApproximatelyEqual(sample, InverseRoundTripTol, InverseRoundTripTol));
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0, 0.0, 0.0, 0.0)]
    [InlineData(12.5, -4.2, 1.8, 0.25, -0.4, 1.75)]
    [InlineData(-8.0, 15.3, -2.5, -0.7, 0.55, -2.4)]
    [InlineData(0.35, -0.12, 0.48, Math.PI * 0.5, 0.0, Math.PI)]
    public void InverseAndRoundTrip_AchieveSub1e12Accuracy(
        double tx, double ty, double tz,
        double rollRad, double pitchRad, double yawRad)
    {
        var t = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(tx, ty, tz), rollRad, pitchRad, yawRad);
        var tInv = t.Inverse();

        Assert.True((t * tInv).IsApproximatelyEqual(RigidTransform3D.Identity, InverseRoundTripTol, InverseRoundTripTol));
        Assert.True((tInv * t).IsApproximatelyEqual(RigidTransform3D.Identity, InverseRoundTripTol, InverseRoundTripTol));

        var point = new Vec3(2.4, -3.1, 0.9);
        var forwardPoint = t.TransformPoint(point);
        var roundTripPoint = tInv.TransformPoint(forwardPoint);
        AssertVecClose(point, roundTripPoint, InverseRoundTripTol);

        var vector = new Vec3(-1.1, 0.7, 2.2);
        var forwardVector = t.TransformVector(vector);
        var roundTripVector = tInv.TransformVector(forwardVector);
        Assert.Equal(vector.Length, forwardVector.Length, 12);
        AssertVecClose(vector, roundTripVector, InverseRoundTripTol);
    }

    [Fact]
    public void Composition_IsAssociativeAndRespectsPointVsVectorSemantics()
    {
        var tA = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(2.0, 3.0, -1.0), 0.1, -0.2, 0.8);
        var tB = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(-0.5, 1.2, 0.4), -0.3, 0.15, -1.2);
        var tC = RigidTransform3D.FromTranslationAndRpyRad(new Vec3(0.4, -0.2, 0.3), 0.2, 0.25, 0.4);

        var leftAssoc = (tA * tB) * tC;
        var rightAssoc = tA * (tB * tC);
        Assert.True(leftAssoc.IsApproximatelyEqual(rightAssoc, InverseRoundTripTol, InverseRoundTripTol));

        // (A * B)^-1 == B^-1 * A^-1
        var invProduct = (tA * tB).Inverse();
        var productInv = tB.Inverse() * tA.Inverse();
        Assert.True(invProduct.IsApproximatelyEqual(productInv, InverseRoundTripTol, InverseRoundTripTol));

        // Sequential application matches composed transform.
        var pC = new Vec3(1.5, -0.7, 0.25);
        var pASeq = tA.TransformPoint(tB.TransformPoint(tC.TransformPoint(pC)));
        var pAComp = leftAssoc.TransformPoint(pC);
        AssertVecClose(pASeq, pAComp, InverseRoundTripTol);

        // Pure translation moves points but leaves free vectors invariant.
        var pureShift = RigidTransform3D.FromTranslation(new Vec3(10.0, -5.0, 2.0));
        AssertVecClose(new Vec3(11.0, -3.0, 5.0), pureShift.TransformPoint(new Vec3(1.0, 2.0, 3.0)), InverseRoundTripTol);
        AssertVecClose(new Vec3(1.0, 2.0, 3.0), pureShift.TransformVector(new Vec3(1.0, 2.0, 3.0)), InverseRoundTripTol);
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(0.0, 0.0, 90.0)]
    [InlineData(15.0, -22.5, 137.0)]
    [InlineData(-45.0, 30.0, -110.0)]
    [InlineData(179.0, 0.0, -179.0)]
    public void RigidTransform3D_MatchesOrientationBodyToWorldAndWorldToBodyWithin1e9(
        double rollDeg, double pitchDeg, double yawDeg)
    {
        var orientation = new Orientation(rollDeg, pitchDeg, yawDeg);
        var fromRpy = RigidTransform3D.FromTranslationAndRpyDeg(Vec3.Zero, rollDeg, pitchDeg, yawDeg);
        var fromOrientation = RigidTransform3D.FromOrientation(Vec3.Zero, orientation);

        Assert.True(fromRpy.IsApproximatelyEqual(fromOrientation, BodyToWorldAgreementTol, BodyToWorldAgreementTol));

        var bodyVec = new Vec3(1.75, -0.8, 2.3);
        var worldViaOrientation = orientation.BodyToWorld(bodyVec);
        var worldViaTransform = fromRpy.TransformVector(bodyVec);
        AssertVecClose(worldViaOrientation, worldViaTransform, BodyToWorldAgreementTol);

        var backViaOrientation = orientation.WorldToBody(worldViaOrientation);
        var backViaTransform = fromRpy.Inverse().TransformVector(worldViaTransform);
        AssertVecClose(backViaOrientation, backViaTransform, BodyToWorldAgreementTol);

        var pose = new VehiclePose(4.5, -2.0, -1.2, yawDeg, "map");
        var attitude = new VehicleAttitude(rollDeg, pitchDeg, yawDeg, 0, 0, 0);
        var fromPose = RigidTransform3D.FromVehiclePose(pose, attitude);
        var pointInWorld = fromPose.TransformPoint(bodyVec);
        var expectedInWorld = new Vec3(pose.X, pose.Y, pose.Z) + orientation.BodyToWorld(bodyVec);
        AssertVecClose(expectedInWorld, pointInWorld, BodyToWorldAgreementTol);
    }

    [Fact]
    public void FrameTree_ResolvesFullMapOdomBaseLinkSensorLinkAndSiblingPaths()
    {
        // Static mounts rooted at base_link (never mix time-varying vehicle poses into StaticFrameTree!)
        var baseFromLidar = RigidTransform3D.FromTranslationAndRpyDeg(new Vec3(0.45, 0.0, 0.20), 0.0, 0.0, 0.0);
        var baseFromImu = RigidTransform3D.FromTranslationAndRpyDeg(new Vec3(-0.10, 0.05, 0.08), 0.0, 0.0, 90.0);
        var lidarFromSensor = RigidTransform3D.FromTranslationAndRpyDeg(new Vec3(0.05, 0.0, 0.02), 0.0, 0.0, 0.0);

        var staticTree = new StaticFrameTree.Builder()
            .RegisterFrame(FrameId.BaseLink, CoordinateConvention.Flu)
            .AddStaticTransform(FrameId.BaseLink, FrameId.LidarLink, baseFromLidar, CoordinateConvention.Flu, CoordinateConvention.Flu)
            .AddStaticTransform(FrameId.BaseLink, FrameId.ImuLink, baseFromImu, CoordinateConvention.Flu, CoordinateConvention.Flu)
            .AddStaticTransform(FrameId.LidarLink, FrameId.SensorLink, lidarFromSensor, CoordinateConvention.Flu, CoordinateConvention.Flu)
            .Build();

        // Sibling static lookup: imu_link -> base_link -> lidar_link -> sensor_link
        var siblingResult = staticTree.ResolveTransform(targetFrame: FrameId.SensorLink, sourceFrame: FrameId.ImuLink);
        Assert.False(siblingResult.IncludesDynamicEdges);
        Assert.Equal(new[] { FrameId.ImuLink, FrameId.BaseLink, FrameId.LidarLink, FrameId.SensorLink }, siblingResult.Path);

        var expectedSensorFromImu = (baseFromLidar * lidarFromSensor).Inverse() * baseFromImu;
        Assert.True(siblingResult.TargetFromSource.IsApproximatelyEqual(expectedSensorFromImu, InverseRoundTripTol, InverseRoundTripTol));

        // Combine static mounts with dynamic map -> odom -> base_link source.
        var tUtc = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var mapFromOdom = RigidTransform3D.FromTranslationAndRpyDeg(new Vec3(10.0, 5.0, 0.0), 0.0, 0.0, 90.0);
        var odomFromBase = RigidTransform3D.FromTranslationAndRpyDeg(new Vec3(2.0, 0.0, -1.5), 0.0, 0.0, 0.0);

        var dynamicSource = new TestDynamicTransformSource(new[]
        {
            new FrameTransformEdge(FrameId.Map, FrameId.Odom, mapFromOdom, CoordinateConvention.Enu, CoordinateConvention.Enu, IsStatic: false, TimestampUtc: tUtc),
            new FrameTransformEdge(FrameId.Odom, FrameId.BaseLink, odomFromBase, CoordinateConvention.Enu, CoordinateConvention.Flu, IsStatic: false, TimestampUtc: tUtc)
        });

        IFrameTransformProvider provider = new CompositeFrameTransformProvider(staticTree, dynamicSource);

        var mapFromSensorResult = provider.ResolveTransform(FrameId.Map, FrameId.SensorLink, tUtc);
        Assert.True(mapFromSensorResult.IncludesDynamicEdges);
        Assert.Equal(tUtc, mapFromSensorResult.ResolvedAtUtc);
        Assert.Equal(new[] { FrameId.SensorLink, FrameId.LidarLink, FrameId.BaseLink, FrameId.Odom, FrameId.Map }, mapFromSensorResult.Path);

        var expectedMapFromSensor = mapFromOdom * odomFromBase * baseFromLidar * lidarFromSensor;
        Assert.True(mapFromSensorResult.TargetFromSource.IsApproximatelyEqual(expectedMapFromSensor, InverseRoundTripTol, InverseRoundTripTol));

        // Bidirectional round-trip: sensor_link -> map -> sensor_link
        var pointInSensor = new Vec3(3.0, -0.5, 0.1);
        var pointInMap = provider.TransformPoint(pointInSensor, FrameId.SensorLink, FrameId.Map, tUtc);
        var backInSensor = provider.TransformPoint(pointInMap, FrameId.Map, FrameId.SensorLink, tUtc);
        AssertVecClose(pointInSensor, backInSensor, InverseRoundTripTol);

        // StaticFrameTree must reject dynamic edges directly.
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder().AddEdge(
                new FrameTransformEdge(FrameId.Odom, FrameId.BaseLink, odomFromBase, CoordinateConvention.Enu, CoordinateConvention.Flu, IsStatic: false)));
    }

    [Fact]
    public void FrameTree_RejectsUnknownFramesDisconnectedSubtreesAndInvalidFrameIds()
    {
        // Invalid FrameId syntax checks.
        Assert.Throws<ArgumentException>(() => FrameId.Parse(""));
        Assert.Throws<ArgumentException>(() => FrameId.Parse("   "));
        Assert.Throws<ArgumentException>(() => FrameId.Parse(" map"));
        Assert.Throws<ArgumentException>(() => FrameId.Parse("/map"));
        Assert.Throws<ArgumentException>(() => FrameId.Parse("a//b"));
        Assert.Throws<ArgumentException>(() => FrameId.Parse("../base_link"));
        Assert.Throws<ArgumentException>(() => FrameId.Parse("frame with spaces"));
        Assert.False(FrameId.TryParse("bad frame!", out _));
        Assert.True(FrameId.TryParse("mavera/base_link", out var namespaced));
        Assert.Equal("mavera/base_link", namespaced.Value);

        var tree = new StaticFrameTree.Builder()
            .AddStaticTransform(FrameId.BaseLink, FrameId.ImuLink, RigidTransform3D.Identity)
            .AddStaticTransform(FrameId.Parse("other_root"), FrameId.Parse("other_child"), RigidTransform3D.Identity)
            .Build();

        var unknown = FrameId.Parse("nonexistent_frame");
        Assert.False(tree.HasFrame(unknown));
        Assert.False(tree.TryGetTransform(FrameId.BaseLink, unknown, out _));
        Assert.Throws<KeyNotFoundException>(() => tree.GetTransform(FrameId.BaseLink, unknown));
        Assert.Throws<KeyNotFoundException>(() => tree.GetTransform(unknown, FrameId.BaseLink));

        // Disconnected forest components must be rejected explicitly.
        Assert.False(tree.TryGetTransform(FrameId.BaseLink, FrameId.Parse("other_child"), out _));
        Assert.Throws<InvalidOperationException>(() => tree.GetTransform(FrameId.BaseLink, FrameId.Parse("other_child")));
    }

    [Fact]
    public void FrameTree_RejectsCyclesSelfLoopsAndMultipleParents()
    {
        var a = FrameId.Parse("frame_a");
        var b = FrameId.Parse("frame_b");
        var c = FrameId.Parse("frame_c");

        // Self-loop rejected.
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder().AddStaticTransform(a, a, RigidTransform3D.Identity));

        // Direct 2-node cycle rejected.
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(a, b, RigidTransform3D.Identity)
                .AddStaticTransform(b, a, RigidTransform3D.Identity));

        // 3-node indirect cycle rejected.
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(a, b, RigidTransform3D.Identity)
                .AddStaticTransform(b, c, RigidTransform3D.Identity)
                .AddStaticTransform(c, a, RigidTransform3D.Identity));

        // Second parent for an existing child frame rejected (strict single-parent tree).
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(a, c, RigidTransform3D.Identity)
                .AddStaticTransform(b, c, RigidTransform3D.Identity));
    }

    [Fact]
    public void NonFiniteAndUninitializedNumericInputs_AreExplicitlyRejected()
    {
        Assert.Throws<ArgumentException>(() => RigidTransform3D.FromTranslation(new Vec3(double.NaN, 0, 0)));
        Assert.Throws<ArgumentException>(() => RigidTransform3D.FromTranslation(new Vec3(0, double.PositiveInfinity, 0)));
        Assert.Throws<ArgumentException>(() => RigidTransform3D.FromTranslationAndQuaternion(Vec3.Zero, 0, 0, 0, 0));
        Assert.Throws<ArgumentException>(() => RigidTransform3D.FromTranslationAndQuaternion(Vec3.Zero, double.NaN, 0, 0, 0));
        Assert.Throws<ArgumentException>(() => RigidTransform3D.FromTranslationAndRpyRad(Vec3.Zero, double.NegativeInfinity, 0, 0));
        Assert.Throws<ArgumentException>(() => SiUnits.DegreesToRadians(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => SiUnits.EnsurePositiveFinite(0.0, "mass"));
        Assert.Throws<ArgumentOutOfRangeException>(() => SiUnits.EnsurePositiveFinite(-1.0, "mass"));

        var uninitialized = default(RigidTransform3D);
        Assert.False(uninitialized.IsValid);
        Assert.Throws<InvalidOperationException>(() => uninitialized.TransformPoint(Vec3.Zero));
        Assert.Throws<InvalidOperationException>(() => uninitialized.Inverse());
        Assert.Throws<ArgumentException>(() => RigidTransform3D.Identity.TransformPoint(new Vec3(0, 0, double.NaN)));
        Assert.Throws<ArgumentException>(() => RigidTransform3D.Identity.TransformVector(new Vec3(double.PositiveInfinity, 0, 0)));
    }

    [Fact]
    public void SiUnitsAndConventions_PreventSilentMixingAndSupportExplicitRightHandedConversions()
    {
        Assert.Equal(Math.PI, SiUnits.DegreesToRadians(180.0), 12);
        Assert.Equal(180.0, SiUnits.RadiansToDegrees(Math.PI), 12);
        Assert.Equal(CoordinateConvention.Enu, SiUnits.CanonicalWorldConvention);
        Assert.Equal(CoordinateConvention.Flu, SiUnits.CanonicalBodyConvention);

        // Right-handed basis preservation (det = +1): R(e_x) x R(e_y) == R(e_z) for all explicit conversions.
        foreach (var conv in new[]
        {
            CoordinateConventionRules.FluToFrd,
            CoordinateConventionRules.EnuToNed,
            CoordinateConventionRules.FluFromOptical,
            CoordinateConventionRules.OpticalFromFlu
        })
        {
            var rx = conv.TransformVector(new Vec3(1, 0, 0));
            var ry = conv.TransformVector(new Vec3(0, 1, 0));
            var rz = conv.TransformVector(new Vec3(0, 0, 1));
            AssertVecClose(rz, Vec3.Cross(rx, ry), InverseRoundTripTol);
        }

        // Exact axis mappings.
        AssertVecClose(new Vec3(1, -2, -3), CoordinateConventionRules.FluToFrd.TransformVector(new Vec3(1, 2, 3)), InverseRoundTripTol);
        AssertVecClose(new Vec3(2, 1, -3), CoordinateConventionRules.EnuToNed.TransformVector(new Vec3(1, 2, 3)), InverseRoundTripTol);
        AssertVecClose(new Vec3(1, 0, 0), CoordinateConventionRules.FluFromOptical.TransformVector(new Vec3(0, 0, 1)), InverseRoundTripTol);
        AssertVecClose(new Vec3(0, -1, 0), CoordinateConventionRules.FluFromOptical.TransformVector(new Vec3(1, 0, 0)), InverseRoundTripTol);
        AssertVecClose(new Vec3(0, 0, -1), CoordinateConventionRules.FluFromOptical.TransformVector(new Vec3(0, 1, 0)), InverseRoundTripTol);

        // Silent mixing of ENU/NED or FLU/FRD or FLU/Optical must be rejected.
        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(FrameId.Map, FrameId.Parse("ned_origin"), RigidTransform3D.Identity, CoordinateConvention.Enu, CoordinateConvention.Ned));

        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(FrameId.BaseLink, FrameId.Parse("frd_imu"), RigidTransform3D.Identity, CoordinateConvention.Flu, CoordinateConvention.Frd));

        Assert.Throws<InvalidOperationException>(() =>
            new StaticFrameTree.Builder()
                .AddStaticTransform(FrameId.BaseLink, FrameId.Parse("cam_optical"), RigidTransform3D.Identity, CoordinateConvention.Flu, CoordinateConvention.Optical));

        // Explicit conversion with allowsConventionChange: true is accepted and accurately transforms coordinates.
        var camFrame = FrameId.Parse("cam_optical");
        var treeWithCamera = new StaticFrameTree.Builder()
            .AddStaticTransform(
                parentFrame: FrameId.BaseLink,
                childFrame: camFrame,
                parentFromChild: RigidTransform3D.FromTranslation(new Vec3(0.5, 0.0, 0.2)) * CoordinateConventionRules.FluFromOptical,
                parentConvention: CoordinateConvention.Flu,
                childConvention: CoordinateConvention.Optical,
                allowsConventionChange: true)
            .Build();

        // Point 2m ahead of optical camera (+Z_optical = 2.0) maps to +X_base = 0.5 + 2.0 = 2.5m.
        var inBase = treeWithCamera.TransformPoint(new Vec3(0.0, 0.0, 2.0), camFrame, FrameId.BaseLink);
        AssertVecClose(new Vec3(2.5, 0.0, 0.2), inBase, InverseRoundTripTol);
    }

    [Fact]
    public void SensorObservationAndVehicleProfile_CarryExplicitFrameAndBuildStaticMounts()
    {
        var imuId = SensorIdentity.Create("imu0", "sim_imu", SensorDataKind.Imu, "imu_link");
        Assert.Equal(FrameId.ImuLink, imuId.GetCoordinateFrameId());
        Assert.Equal(CoordinateConvention.Flu, imuId.GetCoordinateConvention());

        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var sample = SensorSample.Create(
            sensor: imuId,
            source: SensorSourceInfo.Sim("sim_imu"),
            sequence: 1,
            dataKind: SensorDataKind.Imu,
            data: new object(),
            quality: SensorQuality.Good(SensorBackendKind.Sim, "sim_imu", simulated: true),
            timing: SensorTiming.FromCapture(utc, utc, utc));

        var framedAccel = sample.ToFramedVector(new Vec3(0.0, 0.0, -9.80665), "m/s^2");
        Assert.True(framedAccel.IsValid);
        Assert.Equal(FrameId.ImuLink, framedAccel.Frame);
        Assert.Equal(CoordinateConvention.Flu, framedAccel.Convention);
        Assert.Equal(utc, framedAccel.TimestampUtc);

        var sensorProfile = new VehicleSensorProfile(
            Enabled: true,
            Sensors: new[]
            {
                new VehicleSensorMount(
                    Id: "lidar_front",
                    Name: "Front LiDAR",
                    Kind: VehicleSensorKind.Lidar,
                    PositionM: new Vec3(0.6, 0.0, 0.15),
                    RotationDeg: new Vec3(0.0, 0.0, 0.0),
                    FieldOfViewDeg: 270.0,
                    RangeM: 30.0,
                    UpdateRateHz: 10.0,
                    IsPrimary: true,
                    IsRequiredForAutonomy: true,
                    IsEnabled: true,
                    SourceName: "sim_lidar",
                    Tags: new Dictionary<string, string>())
            },
            Tags: new Dictionary<string, string>());

        var profileTree = StaticFrameTree.FromSensorProfile(sensorProfile);
        var lidarFrame = FrameId.Parse("lidar_front");
        Assert.True(profileTree.HasFrame(FrameId.BaseLink));
        Assert.True(profileTree.HasFrame(lidarFrame));
        var pointInBase = profileTree.TransformPoint(new Vec3(1.0, 0.0, 0.0), lidarFrame, FrameId.BaseLink);
        AssertVecClose(new Vec3(1.6, 0.0, 0.15), pointInBase, InverseRoundTripTol);
    }

    private static void AssertVecClose(Vec3 expected, Vec3 actual, double tolerance)
    {
        Assert.True(Math.Abs(expected.X - actual.X) <= tolerance, $"X mismatch: expected {expected.X}, actual {actual.X}");
        Assert.True(Math.Abs(expected.Y - actual.Y) <= tolerance, $"Y mismatch: expected {expected.Y}, actual {actual.Y}");
        Assert.True(Math.Abs(expected.Z - actual.Z) <= tolerance, $"Z mismatch: expected {expected.Z}, actual {actual.Z}");
    }

    private sealed class TestDynamicTransformSource : IDynamicFrameTransformSource
    {
        private readonly IReadOnlyList<FrameTransformEdge> _edges;

        public TestDynamicTransformSource(IReadOnlyList<FrameTransformEdge> edges)
        {
            _edges = edges;
        }

        public IReadOnlyList<FrameTransformEdge> GetDynamicEdges(DateTime? atUtc = null) => _edges;
    }
}

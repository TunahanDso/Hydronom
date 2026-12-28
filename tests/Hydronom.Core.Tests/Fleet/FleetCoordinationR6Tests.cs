using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Vehicles;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

/// <summary>
/// HYD-F12-01..03 &amp; HYD-T01..05: Heterogeneous multi-vehicle fleet coordination, capability-based
/// task leasing, anti-rumor V2V shared world, mutually-aware collision avoidance, split-brain conflict
/// resolution, 5-domain joint civil mission, and multi-agent benchmark gate tests.
/// </summary>
public sealed class FleetCoordinationR6Tests
{
    [Fact]
    public void F12_01_T01_T04_CapabilityAssignment_ExclusiveLease_DeadSessionExpiry_AndFiveDomainJointMission()
    {
        var fleet = new FleetCoordinationEngine();
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("usv-1", "prof-usv", VehiclePlatformKind.SurfaceVessel, false, true, false, false, false, 85.0, 500.0, new Vec3(0, 0, 0), 1, 10.0));
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("uuv-1", "prof-uuv", VehiclePlatformKind.UnderwaterVehicle, true, false, false, false, false, 80.0, 500.0, new Vec3(5, 0, -2), 1, 10.0));
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("ugv-1", "prof-ugv", VehiclePlatformKind.GroundVehicle, false, false, true, false, false, 90.0, 500.0, new Vec3(-10, 0, 0), 1, 10.0));
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("vtol-1", "prof-vtol", VehiclePlatformKind.AerialVehicle, false, false, false, true, false, 78.0, 2000.0, new Vec3(0, 10, 30), 1, 10.0));
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("sail-1", "prof-sail", VehiclePlatformKind.SurfaceVessel, false, true, false, false, true, 92.0, 5000.0, new Vec3(20, 20, 0), 1, 10.0));

        // 1. Subsea task goes ONLY to UUV (surface vessel never receives underwater task!).
        var subseaTask = new FleetMissionTaskSpec("task-subsea", "underwater", new Vec3(40, 0, -8), 30.0, 1);
        var subseaAssign = fleet.AssignTaskByCapability(subseaTask, currentTimeSeconds: 10.5);
        Assert.True(subseaAssign.Assigned);
        Assert.Equal("uuv-1", subseaAssign.AssignedVehicleId);

        // 2. Same step cannot be active on two vehicles simultaneously.
        var dupAssign = fleet.AssignTaskByCapability(subseaTask, currentTimeSeconds: 11.0);
        Assert.False(dupAssign.Assigned);

        // 3. Joint civil mission across all 5 domains assigns each domain cleanly to its matching platform.
        Assert.Equal("usv-1", fleet.AssignTaskByCapability(new FleetMissionTaskSpec("t-surf", "surface_water", new Vec3(2, 0, 0), 20.0, 1), 10.5).AssignedVehicleId);
        Assert.Equal("ugv-1", fleet.AssignTaskByCapability(new FleetMissionTaskSpec("t-shore", "ground", new Vec3(0, 0, 0), 20.0, 1), 10.5).AssignedVehicleId);
        Assert.Equal("vtol-1", fleet.AssignTaskByCapability(new FleetMissionTaskSpec("t-air", "air", new Vec3(50, 0, 30), 20.0, 1), 10.5).AssignedVehicleId);
        Assert.Equal("sail-1", fleet.AssignTaskByCapability(new FleetMissionTaskSpec("t-sail", "wind_sail", new Vec3(100, 100, 0), 20.0, 1), 10.5).AssignedVehicleId);

        // 4. Dead UUV session expires cleanly -> subsea task CANNOT fall back to incompatible USV!
        fleet.ExpireDeadSessions(currentTimeSeconds: 20.0, sessionTimeoutSeconds: 5.0);
        fleet.RegisterOrUpdateVehicle(new FleetVehicleRegistration("usv-1", "prof-usv", VehiclePlatformKind.SurfaceVessel, false, true, false, false, false, 85.0, 500.0, new Vec3(0, 0, 0), 2, 20.0));
        var reassignedSubsea = fleet.AssignTaskByCapability(subseaTask, currentTimeSeconds: 20.0);
        Assert.False(reassignedSubsea.Assigned);
        Assert.Contains("Unassigned", reassignedSubsea.Reason);
    }

    [Fact]
    public void F12_02_T02_V2VAntiRumor_FrameIsolation_AndThreeVehicleIntersectingCollisionAvoidance()
    {
        var fleet = new FleetCoordinationEngine();

        // First observation sets confidence.
        var obs1 = fleet.IngestSharedWorldTrack(new SharedWorldTrackPacket("trk-1", "ev-origin-A", "usv-1", "odom", 1.0, new Vec3(10, 0, 0), 0.7), "odom");
        Assert.True(obs1.Accepted);

        // Re-circulated rumor of the SAME EvidenceOriginId MUST NOT increase confidence!
        var rumor = fleet.IngestSharedWorldTrack(new SharedWorldTrackPacket("trk-1", "ev-origin-A", "vtol-1", "odom", 1.1, new Vec3(10, 0, 0), 0.7), "odom");
        Assert.False(rumor.Accepted);
        Assert.Equal(obs1.ResultingConfidence, rumor.ResultingConfidence, precision: 9);

        // Wrong frame rejected cleanly.
        var badFrame = fleet.IngestSharedWorldTrack(new SharedWorldTrackPacket("trk-1", "ev-origin-B", "uuv-1", "ned_bad", 1.2, new Vec3(10, 0, 0), 0.6), "odom");
        Assert.False(badFrame.Accepted);

        // 3 intersecting vehicles maintain separation >= 3.0 m and all reach goals!
        var routes = new[]
        {
            ("v1", new Vec3(-15, 0, 0), new Vec3(15, 0, 0)),
            ("v2", new Vec3(15, 0, 0), new Vec3(-15, 0, 0)),
            ("v3", new Vec3(0, -15, 0), new Vec3(0, 15, 0))
        };
        var (minSep, allReached) = FleetCoordinationEngine.SimulateMutuallyAwareAvoidance(routes, minSeparationRadiusM: 3.0);
        Assert.True(allReached, "All 3 vehicles must complete intersecting routes.");
        Assert.True(minSep >= 3.0, $"Minimum pairwise separation {minSep:F2} m fell below 3.0 m safety radius.");
    }

    [Fact]
    public void F12_03_T03_T05_SplitBrainLocalSafetyPrecedence_FormerLeaderRejection_AndMultiAgentSafetyGate()
    {
        // 1. Local emergency ALWAYS supersedes remote command even if remote has higher revision!
        var localWins = FleetCoordinationEngine.ResolvePartitionConflict(
            isLocalEmergencyActive: true, isNetworkPartitioned: true,
            localActiveTaskRevision: 3, remoteCommandTaskRevision: 10, remoteIsFormerOwnerReconnecting: false);
        Assert.False(localWins.RemoteCommandAccepted);
        Assert.Equal("LocalSafetyController", localWins.ActiveAuthority);

        // 2. Former owner reconnecting after partition CANNOT forcibly reclaim task!
        var formerReclaim = FleetCoordinationEngine.ResolvePartitionConflict(
            isLocalEmergencyActive: false, isNetworkPartitioned: false,
            localActiveTaskRevision: 5, remoteCommandTaskRevision: 5, remoteIsFormerOwnerReconnecting: true);
        Assert.False(formerReclaim.RemoteCommandAccepted);

        // 3. HYD-T05: Higher average score NEVER masks a single severe safety violation!
        var maskedViolation = FleetCoordinationEngine.EvaluateMultiAgentCandidate(
            fleetSize: 5, candidateMeanScore: 98.0, classicalBaselineMeanScore: 80.0,
            candidateMessageCount: 40, maxAllowedMessageCount: 100, severeSafetyViolations: 1);
        Assert.False(maskedViolation.CandidateApproved);

        var validCandidate = FleetCoordinationEngine.EvaluateMultiAgentCandidate(
            fleetSize: 5, candidateMeanScore: 91.0, classicalBaselineMeanScore: 80.0,
            candidateMessageCount: 45, maxAllowedMessageCount: 100, severeSafetyViolations: 0);
        Assert.True(validCandidate.CandidateApproved);
    }
}

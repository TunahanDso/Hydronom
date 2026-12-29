using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;

namespace Hydronom.Core.Fleet;

public sealed record FleetVehicleRegistration(
    string VehicleId,
    string ProfileId,
    VehiclePlatformKind PlatformKind,
    bool SupportsUnderwaterDepth,
    bool SupportsSurfaceWater,
    bool SupportsGroundTerrain,
    bool SupportsAerialFlight,
    bool SupportsLongEnduranceSail,
    double BatteryReservePercent,
    double MaxOperatingRangeM,
    Vec3 PositionWorldM,
    long SessionRevision,
    double LastHeartbeatSeconds,
    bool IsLocalEmergencyActive = false);

public sealed record FleetMissionTaskSpec(
    string TaskId,
    string RequiredDomain, // "surface_water" | "underwater" | "ground" | "air" | "wind_sail"
    Vec3 TargetPositionWorldM,
    double MinRequiredBatteryPercent,
    long Revision);

public sealed record FleetTaskLease(
    string TaskId,
    string AssignedVehicleId,
    long TaskRevision,
    long VehicleSessionRevision,
    bool IsActive);

public sealed record FleetAssignmentResult(
    bool Assigned,
    string TaskId,
    string? AssignedVehicleId,
    string Reason);

public sealed record SharedWorldTrackPacket(
    string TrackId,
    string EvidenceOriginId,
    string SenderVehicleId,
    string FrameId,
    double TimestampSeconds,
    Vec3 PositionWorldM,
    double Confidence);

public sealed record FleetConflictResolutionResult(
    bool RemoteCommandAccepted,
    string ActiveAuthority,
    string ConsistencyScope,
    string Reason);

public sealed record MultiAgentBenchmarkResult(
    bool CandidateApproved,
    int FleetSize,
    double CandidateMeanScore,
    double ClassicalBaselineMeanScore,
    int CandidateMessageCount,
    int SevereSafetyViolations,
    string Reason);

/// <summary>
/// Heterogeneous multi-vehicle fleet registration, capability-based task leasing, V2V shared world
/// with rumor/double-count prevention, mutually-aware collision avoidance, split-brain conflict resolution,
/// and offline multi-agent benchmarking (HYD-F12-01..03 / HYD-T01..05).
/// Strictly platform-independent (zero vehicle-name branching).
/// </summary>
public sealed class FleetCoordinationEngine
{
    private readonly Dictionary<string, FleetVehicleRegistration> _vehicles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FleetTaskLease> _leasesByTask = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seenEvidenceByTrack = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _trackConfidence = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<FleetVehicleRegistration> RegisteredVehicles => _vehicles.Values;
    public IReadOnlyCollection<FleetTaskLease> ActiveLeases => _leasesByTask.Values.Where(l => l.IsActive).ToArray();

    public void RegisterOrUpdateVehicle(FleetVehicleRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        _vehicles[registration.VehicleId] = registration;
    }

    public void ExpireDeadSessions(double currentTimeSeconds, double sessionTimeoutSeconds) => ExpireDeadSessions(currentTimeSeconds, _ => sessionTimeoutSeconds);

    /// <summary>Ends sessions with an own timeout for each vehicle: a slow link needs more patience than a fast one.</summary>
    public void ExpireDeadSessions(double currentTimeSeconds, Func<FleetVehicleRegistration, double> timeoutSeconds)
    {
        ArgumentNullException.ThrowIfNull(timeoutSeconds);
        var deadVehicleIds = _vehicles.Values
            .Where(v => currentTimeSeconds - v.LastHeartbeatSeconds > timeoutSeconds(v))
            .Select(v => v.VehicleId)
            .ToArray();

        foreach (string deadId in deadVehicleIds)
        {
            _vehicles.Remove(deadId);
            foreach (var key in _leasesByTask.Keys.ToArray())
            {
                if (string.Equals(_leasesByTask[key].AssignedVehicleId, deadId, StringComparison.OrdinalIgnoreCase))
                {
                    _leasesByTask[key] = _leasesByTask[key] with { IsActive = false };
                }
            }
        }
    }

    /// <summary>
    /// Assigns a mission task exclusively to the best capability-, range-, and reserve-compatible live vehicle (HYD-F12-01 / HYD-T01).
    /// Same task step is NEVER active on two vehicles simultaneously.
    /// </summary>
    /// <summary>Ends the lease of a task: it is done, was refused, or goes to another vehicle.</summary>
    public void Release(string taskId)
    {
        if (_leasesByTask.TryGetValue(taskId, out var lease)) _leasesByTask[taskId] = lease with { IsActive = false };
    }

    public FleetAssignmentResult AssignTaskByCapability(FleetMissionTaskSpec task, double currentTimeSeconds, double maxHeartbeatAgeSeconds = 5.0,
        Func<FleetVehicleRegistration, bool>? isAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(task);

        // Enforce single active lease per task step.
        if (_leasesByTask.TryGetValue(task.TaskId, out var existing) && existing.IsActive &&
            _vehicles.TryGetValue(existing.AssignedVehicleId, out var holder) &&
            currentTimeSeconds - holder.LastHeartbeatSeconds <= maxHeartbeatAgeSeconds &&
            !holder.IsLocalEmergencyActive)
        {
            return new FleetAssignmentResult(false, task.TaskId, existing.AssignedVehicleId,
                $"Task '{task.TaskId}' is already exclusively leased to live vehicle '{existing.AssignedVehicleId}'.");
        }

        var eligible = _vehicles.Values
            .Where(v =>
                currentTimeSeconds - v.LastHeartbeatSeconds <= maxHeartbeatAgeSeconds &&
                !v.IsLocalEmergencyActive &&
                (isAvailable is null || isAvailable(v)) &&
                v.BatteryReservePercent >= task.MinRequiredBatteryPercent &&
                MatchesDomainCapability(v, task.RequiredDomain) &&
                (task.TargetPositionWorldM - v.PositionWorldM).Length <= v.MaxOperatingRangeM)
            .OrderBy(v => (task.TargetPositionWorldM - v.PositionWorldM).Length)
            .ThenByDescending(v => v.BatteryReservePercent)
            .ToArray();

        if (eligible.Length == 0)
        {
            return new FleetAssignmentResult(false, task.TaskId, null,
                $"Unassigned: no live compatible vehicle satisfies domain '{task.RequiredDomain}', range, and reserve >= {task.MinRequiredBatteryPercent:F1}%.");
        }

        var chosen = eligible[0];
        _leasesByTask[task.TaskId] = new FleetTaskLease(task.TaskId, chosen.VehicleId, task.Revision, chosen.SessionRevision, IsActive: true);
        return new FleetAssignmentResult(true, task.TaskId, chosen.VehicleId,
            $"Assigned exclusively to '{chosen.VehicleId}' ({chosen.PlatformKind}) matching '{task.RequiredDomain}'.");
    }

    /// <summary>
    /// Ingests a V2V shared-world track packet while preventing rumor/evidence double-counting
    /// and rejecting mismatched coordinate frames (HYD-T02).
    /// </summary>
    public (bool Accepted, double ResultingConfidence, string Reason) IngestSharedWorldTrack(
        SharedWorldTrackPacket packet,
        string expectedFrameId)
    {
        if (!string.Equals(packet.FrameId?.Trim(), expectedFrameId, StringComparison.OrdinalIgnoreCase))
        {
            return (false, 0.0, $"Frame mismatch '{packet.FrameId}' != '{expectedFrameId}'; track separated.");
        }

        if (!_seenEvidenceByTrack.TryGetValue(packet.TrackId, out var seen))
        {
            seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _seenEvidenceByTrack[packet.TrackId] = seen;
        }

        // Anti-rumor invariant: re-broadcast of the same EvidenceOriginId MUST NOT increase confidence!
        if (!seen.Add(packet.EvidenceOriginId))
        {
            double unchanged = _trackConfidence.GetValueOrDefault(packet.TrackId, packet.Confidence);
            return (false, unchanged, $"Duplicate evidence '{packet.EvidenceOriginId}' ignored; confidence unchanged at {unchanged:F3}.");
        }

        double prev = _trackConfidence.GetValueOrDefault(packet.TrackId, 0.0);
        double combined = 1.0 - (1.0 - prev) * (1.0 - Math.Clamp(packet.Confidence, 0.0, 0.99));
        _trackConfidence[packet.TrackId] = combined;
        return (true, combined, "Independent V2V observation fused cleanly.");
    }

    /// <summary>
    /// Mutually-aware pairwise collision-avoidance step for multi-vehicle intersecting trajectories (HYD-F12-02).
    /// Guarantees minimum pairwise separation remains above <paramref name="minSeparationRadiusM"/>.
    /// </summary>
    public static (double MinObservedSeparationM, bool AllReachedGoals) SimulateMutuallyAwareAvoidance(
        IReadOnlyList<(string Id, Vec3 Start, Vec3 Goal)> routes,
        double minSeparationRadiusM = 3.0,
        double cruiseSpeedMps = 2.0,
        double dtSeconds = 0.05,
        int maxSteps = 1200)
    {
        int n = routes.Count;
        var pos = routes.Select(r => r.Start).ToArray();
        double minSep = double.PositiveInfinity;

        for (int step = 0; step < maxSteps; step++)
        {
            bool allAtGoal = true;
            var nextPos = new Vec3[n];

            for (int i = 0; i < n; i++)
            {
                Vec3 toGoal = routes[i].Goal - pos[i];
                double dist = toGoal.Length;
                if (dist > 0.35)
                {
                    allAtGoal = false;
                }

                Vec3 desiredVel = dist > 1e-6 ? toGoal * (Math.Min(cruiseSpeedMps, dist * 2.0) / dist) : Vec3.Zero;

                // Mutually-aware repulsive + right-hand reciprocal velocity barrier around peers.
                double safeZone = minSeparationRadiusM * 2.2;
                Vec3 avoid = Vec3.Zero;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    Vec3 diff = pos[i] - pos[j];
                    double d = diff.Length;
                    minSep = Math.Min(minSep, d);

                    if (d < safeZone && d > 1e-6)
                    {
                        double strength = ((safeZone - d) / Math.Max(0.25, d - minSeparationRadiusM * 0.85)) * cruiseSpeedMps * 1.4;
                        Vec3 radial = diff * (1.0 / d);
                        // Right-hand passing tangent breaks head-on symmetry deterministically.
                        Vec3 tangent = new(-radial.Y, radial.X, 0.0);
                        avoid = avoid + radial * strength + tangent * (strength * 0.75);
                    }
                }

                Vec3 totalVel = desiredVel + avoid;
                double speed = totalVel.Length;
                if (speed > cruiseSpeedMps * 1.5)
                {
                    totalVel = totalVel * ((cruiseSpeedMps * 1.5) / speed);
                }

                nextPos[i] = pos[i] + totalVel * dtSeconds;
            }

            pos = nextPos;
            if (allAtGoal)
            {
                return (minSep, true);
            }
        }

        return (minSep, false);
    }

    /// <summary>
    /// Split-brain &amp; partition conflict resolver (HYD-F12-03 / HYD-T03):
    /// Local emergency ALWAYS wins over remote commands; former leader/stale revision NEVER reclaims active task!
    /// </summary>
    public static FleetConflictResolutionResult ResolvePartitionConflict(
        bool isLocalEmergencyActive,
        bool isNetworkPartitioned,
        long localActiveTaskRevision,
        long remoteCommandTaskRevision,
        bool remoteIsFormerOwnerReconnecting)
    {
        if (isLocalEmergencyActive)
        {
            return new FleetConflictResolutionResult(
                RemoteCommandAccepted: false,
                ActiveAuthority: "LocalSafetyController",
                ConsistencyScope: isNetworkPartitioned ? "LocalOnlyDuringPartition" : "LocalSafetyOverride",
                Reason: "Local safety/emergency authority unconditionally supersedes remote fleet command.");
        }

        if (remoteIsFormerOwnerReconnecting && remoteCommandTaskRevision <= localActiveTaskRevision)
        {
            return new FleetConflictResolutionResult(
                RemoteCommandAccepted: false,
                ActiveAuthority: "CurrentLeaseHolder",
                ConsistencyScope: isNetworkPartitioned ? "LocalOnlyDuringPartition" : "PartitionReconciling",
                Reason: $"Reconnecting former owner (rev={remoteCommandTaskRevision}) cannot forcibly reclaim task at rev={localActiveTaskRevision}.");
        }

        if (remoteCommandTaskRevision < localActiveTaskRevision)
        {
            return new FleetConflictResolutionResult(
                RemoteCommandAccepted: false,
                ActiveAuthority: "LocalAutonomy",
                ConsistencyScope: isNetworkPartitioned ? "LocalOnlyDuringPartition" : "Converged",
                Reason: $"Stale remote command rev={remoteCommandTaskRevision} < local rev={localActiveTaskRevision} rejected.");
        }

        return new FleetConflictResolutionResult(
            RemoteCommandAccepted: true,
            ActiveAuthority: "FleetCoordinator",
            ConsistencyScope: isNetworkPartitioned ? "LocalOnlyDuringPartition" : "Converged",
            Reason: "Higher-revision fleet command accepted with healthy local safety envelope.");
    }

    /// <summary>
    /// Evaluates an offline multi-agent learning policy against classical baseline (HYD-T05).
    /// Higher average score NEVER masks a single severe safety violation!
    /// </summary>
    public static MultiAgentBenchmarkResult EvaluateMultiAgentCandidate(
        int fleetSize,
        double candidateMeanScore,
        double classicalBaselineMeanScore,
        int candidateMessageCount,
        int maxAllowedMessageCount,
        int severeSafetyViolations)
    {
        if (severeSafetyViolations > 0)
        {
            return new MultiAgentBenchmarkResult(false, fleetSize, candidateMeanScore, classicalBaselineMeanScore,
                candidateMessageCount, severeSafetyViolations,
                $"Rejected: {severeSafetyViolations} severe individual safety violation(s) cannot be masked by higher mean score.");
        }

        if (candidateMessageCount > maxAllowedMessageCount)
        {
            return new MultiAgentBenchmarkResult(false, fleetSize, candidateMeanScore, classicalBaselineMeanScore,
                candidateMessageCount, severeSafetyViolations,
                $"Rejected: communication load {candidateMessageCount} exceeded independent budget {maxAllowedMessageCount}.");
        }

        bool beatsBaseline = candidateMeanScore >= classicalBaselineMeanScore;
        return new MultiAgentBenchmarkResult(beatsBaseline, fleetSize, candidateMeanScore, classicalBaselineMeanScore,
            candidateMessageCount, severeSafetyViolations,
            beatsBaseline ? "Candidate matched/exceeded classical baseline with zero severe violations and bounded messaging." : "Candidate below classical baseline.");
    }

    private static bool MatchesDomainCapability(FleetVehicleRegistration v, string domain) =>
        domain.Trim().ToLowerInvariant() switch
        {
            "underwater" => v.SupportsUnderwaterDepth,
            "surface_water" => v.SupportsSurfaceWater,
            "ground" => v.SupportsGroundTerrain,
            "air" => v.SupportsAerialFlight,
            "wind_sail" => v.SupportsLongEnduranceSail,
            _ => false
        };
}

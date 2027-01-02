using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Integration;

namespace Hydronom.Simulation.DigitalTwin;

public enum RolloutRunStatus
{
    Completed = 0,
    AbstainedDeadlineExceeded = 1,
    RejectedBudgetExceeded = 2,
    RejectedInvalidInitialState = 3
}

public enum RolloutCandidateStatus
{
    Feasible = 0,
    InfeasibleCollision = 1,
    InfeasibleEnergyReserve = 2,
    RejectedUnsupportedAxis = 3,
    AbstainedCancelled = 4
}

/// <summary>
/// Per-profile compute, horizon, memory, and candidate budget for predictive virtual rollouts (HYD-ADT-03).
/// </summary>
public sealed record PredictiveRolloutBudget(
    double HorizonSeconds = 4.0,
    double DtSeconds = 0.05,
    int MaxCandidateCount = 8,
    double DeadlineBudgetMs = 250.0,
    int MaxTrajectoryPointsPerFork = 256,
    double MinObstacleClearanceM = 0.75,
    double MinRemainingEnergyWh = 10.0)
{
    public void Validate()
    {
        if (!double.IsFinite(HorizonSeconds) || HorizonSeconds <= 0.0 || HorizonSeconds > 120.0)
            throw new ArgumentOutOfRangeException(nameof(HorizonSeconds));
        if (!double.IsFinite(DtSeconds) || DtSeconds <= 0.0 || DtSeconds > 0.5)
            throw new ArgumentOutOfRangeException(nameof(DtSeconds));
        if (MaxCandidateCount <= 0 || MaxCandidateCount > 64)
            throw new ArgumentOutOfRangeException(nameof(MaxCandidateCount));
        if (!double.IsFinite(DeadlineBudgetMs) || DeadlineBudgetMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(DeadlineBudgetMs));
        if (MaxTrajectoryPointsPerFork <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxTrajectoryPointsPerFork));
    }
}

/// <summary>
/// Optional learned or candidate dynamics model loaded into the Active Digital Twin prediction engine.
/// Strictly bound to a single VehicleId + ProfileId + SHA-256 hash; NEVER modifies simulator hidden plant physics.
/// </summary>
public sealed record TwinDynamicsOverride(
    string ModelHashSha256,
    string ModelVersion,
    string LearningArm,
    string VehicleId,
    string ProfileId,
    double MassKg,
    Vec3 InertiaKgM2,
    Vec3 LinearDragBody,
    Vec3 QuadraticDragBody,
    Vec3 AngularLinearDragBody,
    Vec3 AngularQuadraticDragBody,
    double SailDriveEfficiencyScale = 1.0,
    double RudderYawEffectivenessScale = 1.0)
{
    public static string ComputeCanonicalHash(
        string vehicleId,
        string profileId,
        string learningArm,
        double massKg,
        Vec3 inertia,
        Vec3 linDrag,
        Vec3 quadDrag,
        Vec3 angLinDrag,
        Vec3 angQuadDrag,
        double sailScale = 1.0,
        double rudderScale = 1.0)
    {
        string canonical = string.Format(
            CultureInfo.InvariantCulture,
            "{0}|{1}|{2}|m={3:F6}|I={4:F6},{5:F6},{6:F6}|dl={7:F6},{8:F6},{9:F6}|dq={10:F6},{11:F6},{12:F6}|al={13:F6},{14:F6},{15:F6}|aq={16:F6},{17:F6},{18:F6}|sail={19:F6}|rud={20:F6}",
            vehicleId, profileId, learningArm, massKg,
            inertia.X, inertia.Y, inertia.Z,
            linDrag.X, linDrag.Y, linDrag.Z,
            quadDrag.X, quadDrag.Y, quadDrag.Z,
            angLinDrag.X, angLinDrag.Y, angLinDrag.Z,
            angQuadDrag.X, angQuadDrag.Y, angQuadDrag.Z,
            sailScale, rudderScale);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
}

/// <summary>
/// A virtual candidate action hypothesis evaluated in an isolated state fork (NEVER commands physical actuators).
/// </summary>
public sealed record RolloutCandidateHypothesis(
    string CandidateId,
    bool IsReferencePlan,
    Vec3 ConstantForceBodyN,
    Vec3 ConstantTorqueBodyNm,
    double ElectricalPowerFactorWPerN = 3.5,
    double SteeringPowerWPerNm = 0)
{
    /// <summary>
    /// What the vehicle does in each step of the fork, from the predicted state. Null keeps the constant force and moment. A constant moment predicts
    /// a vehicle that never stops turning, so its place and its energy are wrong as soon as the turn is shorter than the horizon.
    /// </summary>
    public Func<RigidBody6DofState, RolloutAction>? Act { get; init; }

    /// <summary>Power that the vehicle needs without moving.</summary>
    public double HotelPowerW { get; init; } = 25.0;
}

/// <param name="PassiveForceBodyN">Force that needs no energy, such as the weight.</param>
public readonly record struct RolloutAction(Vec3 ForceBodyN, Vec3 TorqueBodyNm, Vec3 PassiveForceBodyN = default)
{
    /// <summary>Moment that needs no energy, such as the one of tyres that are dragged sideways.</summary>
    public Vec3 PassiveTorqueBodyNm { get; init; }
}

public sealed record RolloutCandidateOutcome(
    string CandidateId,
    bool IsReferencePlan,
    RolloutCandidateStatus Status,
    RigidBody6DofState FinalState,
    double PeakSpeedMps,
    double PredictedEnergyWh,
    double RemainingEnergyWh,
    double MinObstacleClearanceM,
    double UncertaintyRadiusAtHorizonM,
    bool HasActuationAuthority,
    string Reason)
{
    /// <summary>Time after the initial state that <see cref="FinalState"/> belongs to. Null when the fork did not run to its end.</summary>
    public double? HorizonSeconds { get; init; }
}

public sealed record PredictiveRolloutManifest(
    RolloutRunStatus Status,
    string ProfileId,
    string VehicleId,
    int Seed,
    double HorizonSeconds,
    double DtSeconds,
    double ComputeElapsedMs,
    bool ForkHasDeviceAuthority,
    IReadOnlyList<RolloutCandidateOutcome> Candidates,
    string RolloutDigestSha256,
    string Reason);

/// <summary>
/// Isolated virtual predictive rollout engine (HYD-ADT-03).
/// Clones isolated state forks from a valid snapshot, integrates nominal profile dynamics via
/// existing <see cref="SimulationEngine"/>, evaluates collision clearance and energy feasibility,
/// enforces capability-axis checks and strict compute/deadline budgets, and holds ZERO device/HydroLink authority.
/// </summary>
public sealed class PredictiveRolloutEngine
{
    /// <summary>
    /// Architectural invariant: virtual forks NEVER hold physical device or HydroLink command authority.
    /// </summary>
    public bool ForkHasActuationAuthority => false;

    public PredictiveRolloutManifest EvaluateRollouts(
        VehicleProfile profile,
        RigidBody6DofState initialState,
        Vec3 environmentFlowWorldMps,
        double initialUncertaintyStdM,
        double currentBatteryWh,
        IReadOnlyList<RolloutCandidateHypothesis> candidates,
        IReadOnlyList<Collider3D>? obstacles = null,
        PredictiveRolloutBudget? budget = null,
        int deterministicSeed = 1337,
        CancellationToken cancellationToken = default,
        Func<double>? elapsedMsProvider = null,
        TwinDynamicsOverride? dynamicsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(candidates);

        var effBudget = budget ?? new PredictiveRolloutBudget();
        effBudget.Validate();

        var sw = Stopwatch.StartNew();
        double GetElapsedMs() => elapsedMsProvider is not null ? elapsedMsProvider() : sw.Elapsed.TotalMilliseconds;

        if (!initialState.IsFinite || !double.IsFinite(initialUncertaintyStdM) || initialUncertaintyStdM < 0.0)
        {
            return new PredictiveRolloutManifest(
                RolloutRunStatus.RejectedInvalidInitialState,
                profile.Identity.ProfileId,
                profile.Identity.VehicleId,
                deterministicSeed,
                effBudget.HorizonSeconds,
                effBudget.DtSeconds,
                GetElapsedMs(),
                ForkHasDeviceAuthority: false,
                Array.Empty<RolloutCandidateOutcome>(),
                string.Empty,
                "Initial state or uncertainty is non-finite.");
        }

        if (candidates.Count == 0 || candidates.Count > effBudget.MaxCandidateCount)
        {
            return new PredictiveRolloutManifest(
                RolloutRunStatus.RejectedBudgetExceeded,
                profile.Identity.ProfileId,
                profile.Identity.VehicleId,
                deterministicSeed,
                effBudget.HorizonSeconds,
                effBudget.DtSeconds,
                GetElapsedMs(),
                ForkHasDeviceAuthority: false,
                Array.Empty<RolloutCandidateOutcome>(),
                string.Empty,
                $"Candidate count {candidates.Count} outside allowed [1, {effBudget.MaxCandidateCount}] budget.");
        }

        int steps = Math.Max(1, (int)Math.Round(effBudget.HorizonSeconds / effBudget.DtSeconds));
        if (steps > effBudget.MaxTrajectoryPointsPerFork)
        {
            return new PredictiveRolloutManifest(
                RolloutRunStatus.RejectedBudgetExceeded,
                profile.Identity.ProfileId,
                profile.Identity.VehicleId,
                deterministicSeed,
                effBudget.HorizonSeconds,
                effBudget.DtSeconds,
                GetElapsedMs(),
                ForkHasDeviceAuthority: false,
                Array.Empty<RolloutCandidateOutcome>(),
                string.Empty,
                $"Step count {steps} exceeds MaxTrajectoryPointsPerFork ({effBudget.MaxTrajectoryPointsPerFork}).");
        }

        if (dynamicsOverride is not null)
        {
            if (!string.Equals(dynamicsOverride.VehicleId, profile.Identity.VehicleId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(dynamicsOverride.ProfileId, profile.Identity.ProfileId, StringComparison.OrdinalIgnoreCase))
            {
                return new PredictiveRolloutManifest(
                    RolloutRunStatus.RejectedInvalidInitialState,
                    profile.Identity.ProfileId,
                    profile.Identity.VehicleId,
                    deterministicSeed,
                    effBudget.HorizonSeconds,
                    effBudget.DtSeconds,
                    GetElapsedMs(),
                    ForkHasDeviceAuthority: false,
                    Array.Empty<RolloutCandidateOutcome>(),
                    string.Empty,
                    $"LEARNED_MODEL_IDENTITY_MISMATCH: model=({dynamicsOverride.VehicleId}/{dynamicsOverride.ProfileId}) vs active=({profile.Identity.VehicleId}/{profile.Identity.ProfileId}).");
            }
            if (!double.IsFinite(dynamicsOverride.MassKg) || dynamicsOverride.MassKg <= 0.0 ||
                !double.IsFinite(dynamicsOverride.InertiaKgM2.X) || dynamicsOverride.InertiaKgM2.X <= 0.0 ||
                !double.IsFinite(dynamicsOverride.InertiaKgM2.Y) || dynamicsOverride.InertiaKgM2.Y <= 0.0 ||
                !double.IsFinite(dynamicsOverride.InertiaKgM2.Z) || dynamicsOverride.InertiaKgM2.Z <= 0.0)
            {
                return new PredictiveRolloutManifest(
                    RolloutRunStatus.RejectedInvalidInitialState,
                    profile.Identity.ProfileId,
                    profile.Identity.VehicleId,
                    deterministicSeed,
                    effBudget.HorizonSeconds,
                    effBudget.DtSeconds,
                    GetElapsedMs(),
                    ForkHasDeviceAuthority: false,
                    Array.Empty<RolloutCandidateOutcome>(),
                    string.Empty,
                    "LEARNED_MODEL_INVALID_PHYSICAL_PARAMETERS");
            }
        }

        var capability = VehicleCapabilityProfileFactory.FromVehicleProfile(profile);
        var bodyParams = dynamicsOverride is not null
            ? new RigidBody6DofParameters(
                MassKg: dynamicsOverride.MassKg,
                InertiaBody: InertiaTensor3x3.FromDiagonal(dynamicsOverride.InertiaKgM2.X, dynamicsOverride.InertiaKgM2.Y, dynamicsOverride.InertiaKgM2.Z),
                AddedMassBodyKg: profile.Physical.Hydrodynamics is { } h
                    ? new Vec3(h.AddedMassSurgeKg, h.AddedMassSwayKg, h.AddedMassHeaveKg)
                    : Vec3.Zero)
            : BuildNominalParameters(profile);
        var linDrag = dynamicsOverride?.LinearDragBody ?? profile.Physical.Hydrodynamics?.LinearDrag ?? new Vec3(4.0, 8.0, 8.0);
        var quadDrag = dynamicsOverride?.QuadraticDragBody ?? profile.Physical.Hydrodynamics?.QuadraticDrag ?? new Vec3(2.0, 4.0, 4.0);
        var angDrag = dynamicsOverride?.AngularLinearDragBody ?? profile.Physical.Hydrodynamics?.AngularLinearDrag ?? new Vec3(2.0, 2.0, 2.0);
        var inertia = dynamicsOverride?.InertiaKgM2 ?? profile.Physical.Mass.InertiaKgM2;
        var mass = new Vec3(bodyParams.MassKg, bodyParams.MassKg, bodyParams.MassKg) + bodyParams.AddedMassBodyKg;
        var angQuadDrag = dynamicsOverride?.AngularQuadraticDragBody ?? Vec3.Zero;
        double vehicleRadius = Math.Max(0.2, profile.Physical.CollisionRadiusM);
        var obstacleList = obstacles ?? Array.Empty<Collider3D>();

        // Deterministic ordering by CandidateId so output order & digest never depend on non-deterministic scheduling.
        var orderedCandidates = candidates
            .OrderByDescending(c => c.IsReferencePlan)
            .ThenBy(c => c.CandidateId, StringComparer.Ordinal)
            .ToArray();

        var outcomes = new List<RolloutCandidateOutcome>(orderedCandidates.Length);

        foreach (var cand in orderedCandidates)
        {
            if (cancellationToken.IsCancellationRequested || GetElapsedMs() > effBudget.DeadlineBudgetMs)
            {
                return new PredictiveRolloutManifest(
                    RolloutRunStatus.AbstainedDeadlineExceeded,
                    profile.Identity.ProfileId,
                    profile.Identity.VehicleId,
                    deterministicSeed,
                    effBudget.HorizonSeconds,
                    effBudget.DtSeconds,
                    GetElapsedMs(),
                    ForkHasDeviceAuthority: false,
                    outcomes,
                    string.Empty,
                    $"Rollout exceeded deadline budget ({effBudget.DeadlineBudgetMs:F1} ms) or was cancelled; abstained cleanly.");
            }

            // Capability-axis validation: reject unsupported axis commands fail-closed!
            string? axisError = ValidateAxisCapability(cand, profile, capability);
            if (axisError is not null)
            {
                outcomes.Add(new RolloutCandidateOutcome(
                    CandidateId: cand.CandidateId,
                    IsReferencePlan: cand.IsReferencePlan,
                    Status: RolloutCandidateStatus.RejectedUnsupportedAxis,
                    FinalState: initialState,
                    PeakSpeedMps: initialState.LinearVelocityWorldMps.Length,
                    PredictedEnergyWh: 0.0,
                    RemainingEnergyWh: currentBatteryWh,
                    MinObstacleClearanceM: double.PositiveInfinity,
                    UncertaintyRadiusAtHorizonM: initialUncertaintyStdM,
                    HasActuationAuthority: false,
                    Reason: axisError));
                continue;
            }

            // Clone isolated virtual simulation engine fork (value-type RigidBody6DofState guarantees zero origin mutation!).
            var forkClock = new DeterministicSimulationClock(DateTime.UnixEpoch, TimeSpan.FromSeconds(effBudget.DtSeconds));
            var forkEngine = new SimulationEngine(
                parameters: bodyParams,
                clock: forkClock,
                initialState: initialState,
                method: IntegrationMethod.RungeKutta4);
            double peakSpeed = initialState.LinearVelocityWorldMps.Length;
            double minClearance = double.PositiveInfinity;
            double totalEnergyJ = 0.0;
            bool abortedForDeadline = false;

            for (int s = 0; s < steps; s++)
            {
                if (cancellationToken.IsCancellationRequested || GetElapsedMs() > effBudget.DeadlineBudgetMs)
                {
                    abortedForDeadline = true;
                    break;
                }

                var cur = forkEngine.CurrentState;
                Vec3 relVelWorld = cur.LinearVelocityWorldMps - environmentFlowWorldMps;
                Vec3 relVelBody = cur.Orientation.WorldToBody(relVelWorld);

                var spin = cur.AngularVelocityBodyRadPerSec;
                var action = cand.Act?.Invoke(cur) ?? new RolloutAction(cand.ConstantForceBodyN, cand.ConstantTorqueBodyNm);
                var push = action.ForceBodyN + action.PassiveForceBodyN;
                var turn = action.TorqueBodyNm + action.PassiveTorqueBodyNm;

                // Force on one axis with the drag at the end of the step. With the drag at its start, a light axis with much drag swings up without limit.
                double Net(double applied, double linear, double quadratic, double speed, double inertiaOrMass)
                {
                    double damping = linear + quadratic * Math.Abs(speed);
                    return (applied - damping * speed) / (1.0 + damping * effBudget.DtSeconds / inertiaOrMass);
                }
                Vec3 netForceBody = new(Net(push.X, linDrag.X, quadDrag.X, relVelBody.X, mass.X), Net(push.Y, linDrag.Y, quadDrag.Y, relVelBody.Y, mass.Y),
                    Net(push.Z, linDrag.Z, quadDrag.Z, relVelBody.Z, mass.Z));
                Vec3 netTorqueBody = new(Net(turn.X, angDrag.X, angQuadDrag.X, spin.X, inertia.X),
                    Net(turn.Y, angDrag.Y, angQuadDrag.Y, spin.Y, inertia.Y), Net(turn.Z, angDrag.Z, angQuadDrag.Z, spin.Z, inertia.Z));
                var wrench = Wrench6Dof.FromBodyWrench(netForceBody, netTorqueBody, cur.Orientation);

                var after = forkEngine.StepStateOnly(wrench);
                peakSpeed = Math.Max(peakSpeed, after.LinearVelocityWorldMps.Length);
                totalEnergyJ += (cand.HotelPowerW + action.ForceBodyN.Length * cand.ElectricalPowerFactorWPerN
                    + action.TorqueBodyNm.Length * cand.SteeringPowerWPerNm) * effBudget.DtSeconds;

                if (obstacleList.Count > 0)
                {
                    var vehCollider = Collider3D.Sphere(profile.Identity.VehicleId, after.PositionWorldM, vehicleRadius);
                    foreach (var obs in obstacleList)
                    {
                        var col = CollisionDetector3D.Evaluate(vehCollider, obs);
                        minClearance = Math.Min(minClearance, col.IsColliding ? -col.PenetrationDepthM : col.ClearanceM);
                    }
                }
            }

            if (abortedForDeadline)
            {
                return new PredictiveRolloutManifest(
                    RolloutRunStatus.AbstainedDeadlineExceeded,
                    profile.Identity.ProfileId,
                    profile.Identity.VehicleId,
                    deterministicSeed,
                    effBudget.HorizonSeconds,
                    effBudget.DtSeconds,
                    GetElapsedMs(),
                    ForkHasDeviceAuthority: false,
                    outcomes,
                    string.Empty,
                    $"Rollout cancelled mid-fork due to deadline budget ({effBudget.DeadlineBudgetMs:F1} ms).");
            }

            double energyWh = totalEnergyJ / 3600.0;
            double remainingWh = Math.Max(0.0, currentBatteryWh - energyWh);
            double uncertaintyHorizon = initialUncertaintyStdM + 0.04 * effBudget.HorizonSeconds * (1.0 + 0.2 * peakSpeed);

            RolloutCandidateStatus status;
            string reason;
            if (minClearance < effBudget.MinObstacleClearanceM)
            {
                status = RolloutCandidateStatus.InfeasibleCollision;
                reason = $"Predicted obstacle clearance {minClearance:F2} m below safety floor {effBudget.MinObstacleClearanceM:F2} m.";
            }
            else if (remainingWh < effBudget.MinRemainingEnergyWh)
            {
                status = RolloutCandidateStatus.InfeasibleEnergyReserve;
                reason = $"Predicted remaining energy {remainingWh:F2} Wh below reserve floor {effBudget.MinRemainingEnergyWh:F2} Wh.";
            }
            else
            {
                status = RolloutCandidateStatus.Feasible;
                reason = "Virtual fork feasible within nominal physics, clearance, and energy envelope.";
            }

            outcomes.Add(new RolloutCandidateOutcome(
                CandidateId: cand.CandidateId,
                IsReferencePlan: cand.IsReferencePlan,
                Status: status,
                FinalState: forkEngine.CurrentState,
                PeakSpeedMps: peakSpeed,
                PredictedEnergyWh: energyWh,
                RemainingEnergyWh: remainingWh,
                MinObstacleClearanceM: minClearance,
                UncertaintyRadiusAtHorizonM: uncertaintyHorizon,
                HasActuationAuthority: false,
                Reason: reason) { HorizonSeconds = steps * effBudget.DtSeconds });
        }

        string digest = ComputeManifestDigest(profile.Identity.ProfileId, deterministicSeed, effBudget, outcomes, dynamicsOverride?.ModelHashSha256);
        return new PredictiveRolloutManifest(
            RolloutRunStatus.Completed,
            profile.Identity.ProfileId,
            profile.Identity.VehicleId,
            deterministicSeed,
            effBudget.HorizonSeconds,
            effBudget.DtSeconds,
            GetElapsedMs(),
            ForkHasDeviceAuthority: false,
            outcomes,
            digest,
            "All virtual rollout forks completed deterministically without mutating live state or acquiring actuation authority.");
    }

    private static string? ValidateAxisCapability(
        RolloutCandidateHypothesis cand,
        VehicleProfile profile,
        VehicleCapabilityProfile cap)
    {
        if (!double.IsFinite(cand.SteeringPowerWPerNm) || cand.SteeringPowerWPerNm < 0)
            return "Invalid steering power coefficient";
        if (Math.Abs(cand.ConstantForceBodyN.Y) > 1e-3 && !cap.CanGenerateLateralForce)
        {
            return $"Candidate '{cand.CandidateId}' requested lateral sway force ({cand.ConstantForceBodyN.Y:F1} N), unsupported by profile '{profile.Identity.ProfileId}'.";
        }

        if (Math.Abs(cand.ConstantForceBodyN.Z) > 1e-3 && !profile.Actuation.HasVerticalAuthority)
        {
            return $"Candidate '{cand.CandidateId}' requested vertical heave force ({cand.ConstantForceBodyN.Z:F1} N), unsupported by profile '{profile.Identity.ProfileId}'.";
        }

        if (cand.ConstantForceBodyN.X < -1e-3 && !cap.HasReverseAuthority)
        {
            return $"Candidate '{cand.CandidateId}' requested reverse surge ({cand.ConstantForceBodyN.X:F1} N), unsupported by profile '{profile.Identity.ProfileId}'.";
        }

        return null;
    }

    private static RigidBody6DofParameters BuildNominalParameters(VehicleProfile profile)
    {
        var m = profile.Physical.Mass;
        var hydro = profile.Physical.Hydrodynamics;
        return new RigidBody6DofParameters(
            MassKg: m.MassKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(m.InertiaKgM2.X, m.InertiaKgM2.Y, m.InertiaKgM2.Z),
            AddedMassBodyKg: hydro is not null
                ? new Vec3(hydro.AddedMassSurgeKg, hydro.AddedMassSwayKg, hydro.AddedMassHeaveKg)
                : Vec3.Zero);
    }

    private static string ComputeManifestDigest(
        string profileId,
        int seed,
        PredictiveRolloutBudget budget,
        IReadOnlyList<RolloutCandidateOutcome> outcomes,
        string? modelHashSha256 = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(modelHashSha256))
            sb.AppendFormat(CultureInfo.InvariantCulture, "model={0}|", modelHashSha256);
        sb.AppendFormat(CultureInfo.InvariantCulture, "{0}|{1}|{2:F3}|{3:F4}|", profileId, seed, budget.HorizonSeconds, budget.DtSeconds);
        foreach (var o in outcomes)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0}:{1}:{2:F6},{3:F6},{4:F6}:{5:F6};",
                o.CandidateId,
                (int)o.Status,
                o.FinalState.PositionWorldM.X,
                o.FinalState.PositionWorldM.Y,
                o.FinalState.PositionWorldM.Z,
                o.PredictedEnergyWh);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}

using System.Linq;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;
using Xunit;

namespace Hydronom.Runtime.Tests.DigitalTwin;

/// <summary>
/// HYD-ADT-05, HYD-ADT-06, and HYD-A14: Hybrid AI-Physics prediction, causal predictive decision
/// integration (Shadow zero-impact vs SIL predictive causal divergence), and C10 software acceptance gate tests.
/// </summary>
public sealed class HybridAiAndPredictiveDecisionTests
{
    private static VehicleProfile LoadMaveraProfile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        string profilesRoot = Path.Combine(dir!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        return profiles.Single(p => string.Equals(p.Identity.ProfileId, "hydronom_usv_mavera_2026", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Adt05_HybridAiPhysics_NominalFallbackWhenAiDisabledOrOodOrWorkerFault_ZeroDirectAuthority()
    {
        var usv = LoadMaveraProfile();
        var predictor = new HybridAiPhysicsPredictor();
        var candidates = new[]
        {
            new RolloutCandidateHypothesis("ref", IsReferencePlan: true, new Vec3(30, 0, 0), Vec3.Zero)
        };

        // 1. AI disabled -> nominal twin works identically with zero residual.
        var aiOff = predictor.Predict(usv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, candidates, null,
            aiEnabled: false, workerHealthy: true, withinOperationalEnvelope: true, 0.05, 0.05, 0.3, "hybrid-v1");
        Assert.False(aiOff.UsedAiResidual);
        Assert.True(aiOff.UsedNominalFallback);
        Assert.Equal(0.0, aiOff.BoundedResidualCorrectionMps2);
        Assert.False(aiOff.HasDirectActuatorAuthority);
        Assert.False(aiOff.MutatedOnlineWeightsOrProfile);

        // 2. OOD or worker loss -> automatic clean fallback to nominal physics!
        var ood = predictor.Predict(usv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, candidates, null,
            aiEnabled: true, workerHealthy: true, withinOperationalEnvelope: false, 0.05, 0.05, 2.5, "hybrid-v1");
        Assert.True(ood.UsedNominalFallback);
        Assert.Equal(0.0, ood.BoundedResidualCorrectionMps2);

        // 3. In-envelope healthy worker -> applies strictly bounded residual (never unbounded!).
        var bounded = predictor.Predict(usv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, candidates, null,
            aiEnabled: true, workerHealthy: true, withinOperationalEnvelope: true, 0.05, 0.05, 5.0, "hybrid-v1");
        Assert.True(bounded.UsedAiResidual);
        Assert.Equal(0.50, bounded.BoundedResidualCorrectionMps2, precision: 9);
        Assert.False(bounded.HasDirectActuatorAuthority);
        Assert.False(bounded.MutatedOnlineWeightsOrProfile);
    }

    [Fact]
    public void Adt06_And_A14_ShadowZeroImpact_PredictiveSilCausalDivergence_StaleRejected_ReplayNoLiveOutput_AndC10Gate()
    {
        var usv = LoadMaveraProfile();
        var rolloutEngine = new PredictiveRolloutEngine();
        var integrator = new PredictiveDecisionIntegrator();

        var obstacle = new[] { Collider3D.Capsule("buoy-ahead", new Vec3(4.0, 0.0, -2.0), new Vec3(4.0, 0.0, 2.0), 0.8) };
        var refHyp = new RolloutCandidateHypothesis("straight_ref", IsReferencePlan: true, new Vec3(36, 0, 0), Vec3.Zero);
        var clearHyp = new RolloutCandidateHypothesis("yaw_clear_alt", IsReferencePlan: false, new Vec3(22, 0, 0), new Vec3(0, 0, 12.0));
        var allHyps = new[] { refHyp, clearHyp };

        var manifest = rolloutEngine.EvaluateRollouts(
            usv, RigidBody6DofState.Zero, Vec3.Zero, 0.1, 200.0, allHyps, obstacle,
            new PredictiveRolloutBudget(HorizonSeconds: 4.0, DtSeconds: 0.05));

        // 1. Shadow mode: strictly ZERO causal effect (selects classic reference even though obstacle is ahead!).
        var shadowDecision = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.Shadow, DataSourceDomainV1.SimulationEstimated,
            refHyp, allHyps, manifest, 5, 5, 10, 10, observationAgeSeconds: 0.05);
        Assert.False(shadowDecision.CausallyChangedFromReference);
        Assert.Equal("straight_ref", shadowDecision.SelectedCandidateId);
        Assert.Equal(PredictiveReason.ModeHasNoEffect, shadowDecision.ReasonCode);
        Assert.False(shadowDecision.EmitsDirectActuatorOutput);

        // 2. Integrated SIL Predictive: valid forecast CAUSALLY changes high-level target to clear alternative!
        var silDecision = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.SimulationEstimated,
            refHyp, allHyps, manifest, 5, 5, 10, 10, observationAgeSeconds: 0.05);
        Assert.True(silDecision.CausallyChangedFromReference);
        Assert.Equal("yaw_clear_alt", silDecision.SelectedCandidateId);
        Assert.NotNull(silDecision.FirstDivergentPredictionReason);
        Assert.Equal(PredictiveReason.AlternativeSelected, silDecision.ReasonCode);
        Assert.Equal(["straight_ref", "yaw_clear_alt"], silDecision.Considered.Select(c => c.CandidateId));
        Assert.Contains(silDecision.Considered, c => c.CandidateId == "straight_ref" && c.Status != RolloutCandidateStatus.Feasible && c.Reason.Length > 0);
        Assert.False(silDecision.EmitsDirectActuatorOutput);

        // 3. Negative: Stale revision OR stale observation age OR unapproved Physical mode has ZERO effect!
        var staleRev = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.SimulationEstimated,
            refHyp, allHyps, manifest, currentTaskRevision: 6, manifestTaskRevision: 5, 10, 10, 0.05);
        Assert.False(staleRev.CausallyChangedFromReference);
        Assert.Equal("straight_ref", staleRev.SelectedCandidateId);
        Assert.Equal(PredictiveReason.RevisionMismatch, staleRev.ReasonCode);

        var staleAge = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.SimulationEstimated,
            refHyp, allHyps, manifest, 5, 5, 10, 10, observationAgeSeconds: 3.5);
        Assert.False(staleAge.CausallyChangedFromReference);
        Assert.Equal((PredictiveReason.StaleObservation, 3.5, 1.0), (staleAge.ReasonCode, staleAge.ObservationAgeSeconds, staleAge.MaxObservationAgeSeconds));

        var unauthPhysical = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.Physical,
            refHyp, allHyps, manifest, 5, 5, 10, 10, 0.05, explicitPhysicalAuthorizationGranted: false);
        Assert.False(unauthPhysical.CausallyChangedFromReference);
        Assert.Equal(PredictiveReason.PhysicalNotAuthorized, unauthPhysical.ReasonCode);

        // 4. Negative: Replay domain NEVER emits live commands!
        var replayDecision = integrator.SelectHighLevelTarget(
            PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.Replay,
            refHyp, allHyps, manifest, 5, 5, 10, 10, 0.05);
        Assert.False(replayDecision.CanEmitLiveCommand);

        // 5. HYD-A14 C10 software acceptance gate blocks unevaluated candidates!
        var uneval = C10SoftwareAcceptanceGate.EvaluateActivation(
            new C10CandidateEvaluationRecord("cand-x", "1.0", C10CandidateVerdictKind.Unevaluated, true, ""));
        Assert.False(uneval.CanEnableInSoftwareSil);

        var accepted = C10SoftwareAcceptanceGate.EvaluateActivation(
            new C10CandidateEvaluationRecord("cand-y", "1.0", C10CandidateVerdictKind.Accepted, true, "Passed held-out SIL A/B"));
        Assert.True(accepted.CanEnableInSoftwareSil);
    }
}

using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.World.Runtime;

namespace Hydronom.Runtime.Control
{
    public sealed record SingleChainActuationOutcome(
        bool Applied,
        DecisionChainValidationResult Validation,
        Vec3 AchievedForceBody,
        Vec3 AchievedTorqueBody,
        ActuatorAllocationReport AllocationReport);

    /// <summary>
    /// Enforces the single causal decision chain across Task, World, Plan, Estimate, Authority, and Actuation (HYD-B05).
    ///
    /// Every target is produced under an immutable StepRevisionVector and atomically re-validated under the
    /// live Task + World revision locks right before ActuatorManager.Apply. Any cancellation, expiry, or
    /// revision change between planning and actuation immediately neutralizes ActuatorManager with zero
    /// application of the stale target and explicit attribution of the changed revision(s).
    /// </summary>
    public sealed class SingleDecisionChainCoordinator
    {
        private readonly RuntimeTaskAuthority _taskAuthority;
        private readonly RuntimeWorldModel _worldModel;
        private readonly ActuatorManager _actuatorManager;
        private readonly ITimeSource _timeSource;
        private readonly HashSet<string> _consumedTargetIds = new(StringComparer.Ordinal);
        private readonly object _consumeGate = new();

        public SingleDecisionChainCoordinator(
            RuntimeTaskAuthority taskAuthority,
            RuntimeWorldModel worldModel,
            ActuatorManager actuatorManager,
            ITimeSource? timeSource = null)
        {
            _taskAuthority = taskAuthority ?? throw new ArgumentNullException(nameof(taskAuthority));
            _worldModel = worldModel ?? throw new ArgumentNullException(nameof(worldModel));
            _actuatorManager = actuatorManager ?? throw new ArgumentNullException(nameof(actuatorManager));
            _timeSource = timeSource ?? SystemTimeSource.Shared;
        }

        public StepRevisionVector CaptureCurrentVector(
            long authorityEpoch,
            long planRevision,
            long estimateRevision,
            string profileDigest)
        {
            return _taskAuthority.WithAuthority((taskRevision, _) =>
                _worldModel.WithRevision(worldRevision =>
                    new StepRevisionVector(
                        AuthorityEpoch: authorityEpoch,
                        TaskRevision: taskRevision,
                        PlanRevision: planRevision,
                        WorldRevision: worldRevision,
                        EstimateRevision: estimateRevision,
                        ProfileDigest: profileDigest)));
        }

        public DecisionStepTarget CreateTarget(
            string targetId,
            StepRevisionVector producedUnder,
            DecisionCommand command,
            TimeSpan validDuration)
        {
            if (string.IsNullOrWhiteSpace(targetId))
                throw new ArgumentException("TargetId is required.", nameof(targetId));
            if (validDuration <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(validDuration), "validDuration must be positive.");

            var producedUtc = _timeSource.UtcNow;
            return new DecisionStepTarget(
                TargetId: targetId.Trim(),
                ProducedUnder: producedUnder,
                ProducedUtc: producedUtc,
                ExpiresUtc: producedUtc + validDuration,
                Command: command ?? DecisionCommand.Zero,
                IsCancelled: false);
        }

        /// <summary>
        /// Atomically validates the target against the live Task + World + Authority + Plan + Estimate + Profile
        /// revisions and either applies it once or neutralizes ActuatorManager immediately.
        /// </summary>
        public SingleChainActuationOutcome TryActuate(
            DecisionStepTarget target,
            long currentAuthorityEpoch,
            long currentPlanRevision,
            long currentEstimateRevision,
            string currentProfileDigest)
        {
            ArgumentNullException.ThrowIfNull(target);

            return _taskAuthority.WithAuthority((liveTaskRevision, hasActiveTask) =>
                _worldModel.WithRevision(liveWorldRevision =>
                {
                    var nowUtc = _timeSource.UtcNow;
                    var liveVector = new StepRevisionVector(
                        AuthorityEpoch: currentAuthorityEpoch,
                        TaskRevision: liveTaskRevision,
                        PlanRevision: currentPlanRevision,
                        WorldRevision: liveWorldRevision,
                        EstimateRevision: currentEstimateRevision,
                        ProfileDigest: currentProfileDigest);

                    bool alreadyConsumed;
                    lock (_consumeGate)
                        alreadyConsumed = _consumedTargetIds.Contains(target.TargetId);

                    if (alreadyConsumed)
                    {
                        var replayValidation = new DecisionChainValidationResult(
                            IsAuthorized: false,
                            ReasonCode: "TARGET_ALREADY_CONSUMED",
                            MismatchedRevisions: new[] { "TargetReuse" },
                            ExpectedRevisions: target.ProducedUnder,
                            ObservedRevisions: liveVector);
                        return NeutralizeWithOutcome(replayValidation);
                    }

                    var validation = DecisionChainGuard.ValidateForActuation(
                        target: target,
                        current: liveVector,
                        evaluationUtc: nowUtc,
                        activeTaskCancelledOrMissing: !hasActiveTask);

                    if (!validation.IsAuthorized)
                    {
                        return NeutralizeWithOutcome(validation);
                    }

                    lock (_consumeGate)
                        _consumedTargetIds.Add(target.TargetId);

                    _actuatorManager.Apply(target.Command);
                    var (hostState, report) = _actuatorManager.ReadHostOutput();

                    return new SingleChainActuationOutcome(
                        Applied: true,
                        Validation: validation,
                        AchievedForceBody: hostState.LinearForce,
                        AchievedTorqueBody: hostState.AngularTorque,
                        AllocationReport: report);
                }));
        }

        private SingleChainActuationOutcome NeutralizeWithOutcome(DecisionChainValidationResult validation)
        {
            _actuatorManager.Neutralize(validation.ReasonCode);
            var (hostState, report) = _actuatorManager.ReadHostOutput();
            return new SingleChainActuationOutcome(
                Applied: false,
                Validation: validation,
                AchievedForceBody: hostState.LinearForce,
                AchievedTorqueBody: hostState.AngularTorque,
                AllocationReport: report);
        }
    }
}

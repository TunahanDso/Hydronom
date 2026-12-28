using Hydronom.Runtime.Control;
using Hydronom.Simulation.Dynamics;
using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.State;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        public ControlIntent? LastConsumedIntent { get; private set; }
        private PhysicsOptions ApplySailEnvironment(SimulationActuationResult gated, ref Vec3 force, ref Vec3 torque)
        {
            if (!_runtime.SimMode ||
                _activeVehicleContext.Profile is not { } p || p.Actuation.HasAnyActiveThruster ||
                !p.Actuation.HasSailAuthority || !p.Actuation.HasRudderAuthority ||
                !double.TryParse(_config["Simulation:WindNorthMps"], NumberStyles.Float, CultureInfo.InvariantCulture, out var north) ||
                !double.IsFinite(north) || Math.Abs(north) > 30)
                return _physics;
            var model = new SailboatDynamicsModel(SailboatPhysicalSpec.FromProfile(p));
            var state = new RigidBody6DofState(_state.Position, _state.Orientation, _state.LinearVelocity, _state.AngularVelocity);
            // Only the final gated request can deflect the virtual rudder. Wind and passive drift persist at neutral.
            // When external hydrust-host is active, rudder authority requires non-faulted, non-neutralized HR/2 ACK.
            bool rudderAuthorized = gated.Mode == "AUTO" && (
                _externalHydRustExecutor is null
                    ? gated.Reason is "ACTUATOR_COMMAND_APPLIED" or "ACTUATOR_OUTPUT_HELD"
                    : gated.Reason is "HYDRUST_HOST_APPLIED" or "HYDRUST_OUTPUT_HELD"
                      && _actuationGate.LastExternalHydRustResult is { Succeeded: true, FaultLatched: false, Neutralized: false });
            var yawRequest = rudderAuthorized ? gated.LimitReport.Output.Tz : 0;
            var wrench = model.ComputeWrench(state, new Vec3(0, north, 0), 40, Math.Clamp(yawRequest * 5, -35, 35)).WrenchWorld;
            force = _state.Orientation.WorldToBody(wrench.ForceWorldN);
            torque = wrench.TorqueBodyNm;
            // The sail model has already applied hull, keel and yaw damping.
            return _physics with { LinearDragBody = Vec3.Zero, QuadraticDragBody = Vec3.Zero,
                AngularLinearDragBody = Vec3.Zero, AngularQuadraticDragBody = Vec3.Zero };
        }

        public PredictiveMotionTargetProposal? LastSilProposal { get; private set; }
        public PredictiveMotionTargetProposal? LatestSilProposal { get; private set; }

        // Isolated SIL energy-reserve evaluation. Preserves EstimatedOnly (zero truth reads), SimMode,
        // Mock motor controller (zero physical I/O), and routes decisions strictly through high-level ControlIntent
        // -> Decision -> Control -> SafetyLimiter -> SimulationActuationGate -> (optional external hydrust-host).
        private ControlIntent EvaluateSilReserve(ControlIntent intent, VehicleState estimate, DecisionStateProvenanceRecord source)
        {
            bool sensorSourceAllowed = _config["SensorSource:Type"] == "None" ||
                (string.Equals(_config["SensorSource:Type"], "TcpJson", StringComparison.OrdinalIgnoreCase) &&
                 !ReadBool(_config, "SensorSource:PreferExternal", true));
            if (!_runtime.SimMode ||
                _runtime.AllowExternalPoseOverrideInSim ||
                !sensorSourceAllowed || _config["MotorController:Type"] != "Mock" ||
                _dualStateSources.Policy != DecisionStateSourcePolicy.EstimatedOnly || !source.Accepted ||
                source.EstimationRevision == null || source.DecisionTruthReadCount != 0 ||
                _activeVehicleContext.Profile is not { } profile ||
                _digitalTwinSession?.Mode is not (TwinModeV1.PredictiveAdvisory or TwinModeV1.Shadow) ||
                _runtimeTelemetryRuntime?.Pipeline.StateStore is not { AcceptedUpdateCount: > 0 } store ||
                !double.TryParse(_config["ActiveDigitalTwin:SilEnergyWh"], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var energy) || !double.IsFinite(energy) || energy <= 0 ||
                intent.Kind != ControlIntentKind.Navigate || _loopWorld.ActiveObjects.Any(o => o.IsBlocking || o.IsObstacleLike))
                return intent;

            double deadlineMs = double.TryParse(_config["ActiveDigitalTwin:RolloutDeadlineMs"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedDeadline) && double.IsFinite(parsedDeadline) && parsedDeadline > 0
                ? parsedDeadline
                : 20.0;

            // Short nominal energy comparison, not a calibrated actuator or wind model.
            var headingError = Math.IEEERemainder(intent.TargetHeadingDeg - estimate.Orientation.YawDeg, 360);
            var yaw = Math.Clamp(headingError / 10, -4, 4);
            var surge = profile.Actuation.HasAnyActiveThruster ? Math.Min(20, intent.DesiredForwardSpeedMps * 10) : 0;
            var reference = new RolloutCandidateHypothesis("track", true, new Vec3(surge,0,0), new Vec3(0,0,yaw), SteeringPowerWPerNm: 5);
            var coast = new RolloutCandidateHypothesis("hold", false, Vec3.Zero, Vec3.Zero);
            var options = new[] { reference, coast };
            var state = new RigidBody6DofState(estimate.Position, estimate.Orientation, estimate.LinearVelocity, estimate.AngularVelocity);
            var observed = store.Current.TimestampUtc;
            var manifest = new PredictiveRolloutEngine().EvaluateRollouts(profile, state, Vec3.Zero, 0.15,
                energy, options, null, new PredictiveRolloutBudget(DeadlineBudgetMs: deadlineMs));
            if (manifest.ComputeElapsedMs > deadlineMs)
                manifest = manifest with { Status = RolloutRunStatus.AbstainedDeadlineExceeded };
            LastSilProposal = new PredictiveDecisionIntegrator().SelectHighLevelTarget(
                _digitalTwinSession.Mode == TwinModeV1.Shadow ? PredictiveDecisionMode.Shadow : PredictiveDecisionMode.IntegratedSilPredictive,
                DataSourceDomainV1.SimulationEstimated, reference, options, manifest,
                _tasks.Revision, _loopTask.Revision, _runtimeWorldModel.Capture().Revision, _loopWorld.Revision,
                (NowUtc() - observed).TotalSeconds, SimulationActuationGate.MaxControlAgeMs / 1000d);
            LatestSilProposal = LastSilProposal;
            if (!LastSilProposal.CausallyChangedFromReference || LastSilProposal.SelectedCandidateId != coast.CandidateId)
                return intent;
            return intent with {
                Kind = ControlIntentKind.HoldPosition, TargetPosition = estimate.Position,
                TargetHeadingDeg = estimate.Orientation.YawDeg, HoldHeading = true,
                DesiredForwardSpeedMps = 0, Reason = "SIL_ENERGY_RESERVE"
            };
        }
    }
}

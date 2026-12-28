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

        private void ApplyEnvironmentalDisturbance(ref Vec3 forceBody)
        {
            if (!_runtime.SimMode)
                return;

            double currentEast = ReadDoubleOrZero(_config, "Simulation:CurrentEastMps");
            double currentNorth = ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps");
            if (Math.Abs(currentEast) > 1e-6 || Math.Abs(currentNorth) > 1e-6)
            {
                // Equivalent opposing hydrodynamic/aerodynamic flow drag on body frame from ambient current/wind.
                var flowWorld = new Vec3(currentEast, currentNorth, 0.0);
                var flowBody = _state.Orientation.WorldToBody(flowWorld);
                var drag = _physics.LinearDragBody;
                forceBody = new Vec3(
                    forceBody.X + flowBody.X * drag.X,
                    forceBody.Y + flowBody.Y * drag.Y,
                    forceBody.Z);
            }
        }

        private static double ReadDoubleOrZero(Microsoft.Extensions.Configuration.IConfiguration config, string key) =>
            double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
                ? value
                : 0.0;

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
                _digitalTwinSession?.Mode is not (TwinModeV1.PredictiveAdvisory or TwinModeV1.Shadow or TwinModeV1.ReplayReadOnly) ||
                _runtimeTelemetryRuntime?.Pipeline.StateStore is not { AcceptedUpdateCount: > 0 } store ||
                !double.TryParse(_config["ActiveDigitalTwin:SilEnergyWh"], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var energy) || !double.IsFinite(energy) || energy <= 0 ||
                intent.Kind != ControlIntentKind.Navigate || _loopWorld.ActiveObjects.Any(o => o.IsBlocking || o.IsObstacleLike))
                return intent;

            if (ReadBool(_config, "ActiveDigitalTwin:SimulateUnavailable", false))
                return intent;

            double deadlineMs = double.TryParse(_config["ActiveDigitalTwin:RolloutDeadlineMs"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedDeadline) && double.IsFinite(parsedDeadline) && parsedDeadline > 0
                ? parsedDeadline
                : 20.0;

            double maxStateAgeSec = double.TryParse(_config["ActiveDigitalTwin:MaxEstimateAgeMs"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedAgeMs) && double.IsFinite(parsedAgeMs) && parsedAgeMs >= 0
                ? parsedAgeMs / 1000.0
                : SimulationActuationGate.MaxControlAgeMs / 1000d;

            double uncertaintyStdM = double.TryParse(_config["ActiveDigitalTwin:SensorUncertaintyStdM"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedUnc) && double.IsFinite(parsedUnc) && parsedUnc > 0
                ? parsedUnc
                : 0.15;
            double maxUncertaintyM = double.TryParse(_config["ActiveDigitalTwin:MaxUncertaintyM"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedMaxUnc) && double.IsFinite(parsedMaxUnc) && parsedMaxUnc > 0
                ? parsedMaxUnc
                : 10.0;

            double currentEast = ReadDoubleOrZero(_config, "Simulation:CurrentEastMps");
            double currentNorth = ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps");
            var envFlowWorld = new Vec3(currentEast, currentNorth, 0.0);
            double disturbanceSpeed = envFlowWorld.Length;

            // Short nominal energy comparison incorporating ambient flow/disturbance burden.
            var headingError = Math.IEEERemainder(intent.TargetHeadingDeg - estimate.Orientation.YawDeg, 360);
            var yaw = Math.Clamp(headingError / 10, -4, 4);
            double disturbancePenaltyN = profile.Actuation.HasAnyActiveThruster ? disturbanceSpeed * 12.0 : 0.0;
            var surge = profile.Actuation.HasAnyActiveThruster ? Math.Min(20, intent.DesiredForwardSpeedMps * 10) + disturbancePenaltyN : 0;
            var reference = new RolloutCandidateHypothesis("track", true, new Vec3(surge, 0, 0), new Vec3(0, 0, yaw), SteeringPowerWPerNm: 5);
            var coast = new RolloutCandidateHypothesis("hold", false, Vec3.Zero, Vec3.Zero);
            var options = new[] { reference, coast };
            var state = new RigidBody6DofState(estimate.Position, estimate.Orientation, estimate.LinearVelocity, estimate.AngularVelocity);
            var observed = store.Current.TimestampUtc;
            var manifest = new PredictiveRolloutEngine().EvaluateRollouts(profile, state, envFlowWorld, uncertaintyStdM,
                energy, options, null, new PredictiveRolloutBudget(DeadlineBudgetMs: deadlineMs));
            if (manifest.ComputeElapsedMs > deadlineMs)
                manifest = manifest with { Status = RolloutRunStatus.AbstainedDeadlineExceeded };
            if (uncertaintyStdM > maxUncertaintyM)
                manifest = manifest with { Status = RolloutRunStatus.RejectedInvalidInitialState, Reason = "DEGRADED_SENSOR_UNCERTAINTY" };

            var dataDomain = _digitalTwinSession.Mode == TwinModeV1.ReplayReadOnly
                ? DataSourceDomainV1.Replay
                : DataSourceDomainV1.SimulationEstimated;
            var decisionMode = _digitalTwinSession.Mode == TwinModeV1.Shadow
                ? PredictiveDecisionMode.Shadow
                : PredictiveDecisionMode.IntegratedSilPredictive;

            double stateAgeSec = (NowUtc() - observed).TotalSeconds;
            if (double.TryParse(_config["ActiveDigitalTwin:ObservedAgeBiasMs"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var ageBiasMs) && double.IsFinite(ageBiasMs) && ageBiasMs > 0)
            {
                stateAgeSec += ageBiasMs / 1000.0;
            }

            LastSilProposal = new PredictiveDecisionIntegrator().SelectHighLevelTarget(
                decisionMode, dataDomain, reference, options, manifest,
                _tasks.Revision, _loopTask.Revision, _runtimeWorldModel.Capture().Revision, _loopWorld.Revision,
                stateAgeSec, maxStateAgeSec);
            LatestSilProposal = LastSilProposal;
            if (!LastSilProposal.CanEmitLiveCommand ||
                !LastSilProposal.CausallyChangedFromReference ||
                LastSilProposal.SelectedCandidateId != coast.CandidateId)
                return intent;
            return intent with {
                Kind = ControlIntentKind.HoldPosition, TargetPosition = estimate.Position,
                TargetHeadingDeg = estimate.Orientation.YawDeg, HoldHeading = true,
                DesiredForwardSpeedMps = 0, Reason = "SIL_ENERGY_RESERVE"
            };
        }
    }
}

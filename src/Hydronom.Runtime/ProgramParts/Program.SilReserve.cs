using Hydronom.Runtime.Control;
using Hydronom.Simulation.Dynamics;
using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.State;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;

partial class Program
{
    /// <summary>Power model of the SIL for the electronics. The energy account and the forecast use the same one; it is not a measurement.</summary>
    internal static double AvionicsPowerW(int activeSensors) => 8.0 + 1.5 * activeSensors;

    internal sealed partial class RuntimeHostEngine
    {
        public ControlIntent? LastConsumedIntent { get; private set; }
        public TwinDynamicsOverride? ActiveTwinDynamicsModel { get; private set; }
        public double LastPredictedTrackEnergyWh { get; private set; }
        public double LastSailRudderDeflectionDeg { get; private set; }
        public double LastWindNorthMps { get; private set; }
        public double? CurrentBatteryWhOverride { get; set; }
        public double? DynamicCurrentEastOverride { get; set; }
        public double? DynamicCurrentNorthOverride { get; set; }
        public double? DynamicWindNorthOverride { get; set; }
        public double DynamicGroundSlipFactor { get; set; }

        /// <summary>Result of the last route search of the planner. Null before the first plan.</summary>
        public Hydronom.Core.Planning.Planners.ObstacleRoute? PlannedRoute => _planningCache.Snapshot(NowUtc()).GlobalPath.Route;
        public bool AdaptiveControlActive { get; private set; }

        private ControlDynamicsAdaptation BuildControlDynamicsAdaptation()
        {
            if (_activeVehicleContext.Profile is not { } profile)
            {
                AdaptiveControlActive = false;
                return ControlDynamicsAdaptation.Disabled;
            }

            // Aerial rotorcraft gravity trim is physical baseline flight-control behavior in ALL modes
            // (Disabled, Shadow, PredictiveAdvisory), preventing runaway climb or free-fall in Studio / Runtime.
            // In Disabled/Shadow mode, ONLY nominal profile mass is used (preserving strict OFF == Shadow equality
            // and AdaptiveControlActive = false). Adaptive gains & learned mass apply ONLY in PredictiveAdvisory!
            bool aerialGravity =
                profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air &&
                ReadBool(_config, "Simulation:EnableAerialFlightPhysics", true);
            double profileMaxPosHeaveN = PlatformCapabilityEvaluator.EvaluateStatic(profile).MaxPositiveHeaveN;

            double airDrag = aerialGravity ? AerialFlightPhysics.SurgeDragNPerMps(profile.Physical.Hydrodynamics?.LinearDrag) : 0.0;

            // Share of the forward force of the vehicle that the control may use. Unset keeps the general bound of the controller.
            double surgeLimitN = Math.Clamp(ReadDouble(_config, "Control:SurgeForceShare", 0.0), 0.0, 1.0) * PlatformCapabilityEvaluator.EvaluateStatic(profile).MaxPositiveSurgeN;

            // Only a vehicle in the water has this drag. The profile of a ground vehicle holds values that its physics does not use.
            var waterDrag = !aerialGravity && profile.Simulation.EnableHydrodynamicDrag && profile.Physical.Hydrodynamics is { Enabled: true } water ? water : null;

            bool enabled = ReadBool(_config, "ActiveDigitalTwin:AdaptiveControlFromActiveTwin", false);
            if (!enabled || _digitalTwinSession?.Mode != TwinModeV1.PredictiveAdvisory)
            {
                AdaptiveControlActive = false;
                return ControlDynamicsAdaptation.Disabled with
                {
                    HoverGravityTrimN = aerialGravity ? AerialFlightPhysics.ComputeHoverThrustN(profile.Physical.Mass.MassKg) : 0.0,
                    MaxPositiveHeaveN = aerialGravity ? profileMaxPosHeaveN : 0.0,
                    AirSurgeDragNPerMps = airDrag,
                    SurgeForceLimitN = surgeLimitN,
                    CruiseCeilingMps = aerialGravity ? profile.Safety.OperationalLimits.MaxForwardSpeedMps : 0.0,
                    AirYawInertiaKgM2 = aerialGravity ? profile.Physical.Mass.InertiaKgM2.Z : 0.0,
                    SurgeMassKg = profile.Physical.Mass.MassKg,
                    YawInertiaKgM2 = profile.Physical.Mass.InertiaKgM2.Z,
                    SurgeDragLinear = waterDrag?.LinearDrag.X ?? 0.0,
                    SurgeDragQuadratic = waterDrag?.QuadraticDrag.X ?? 0.0,
                    YawDragLinear = waterDrag?.AngularLinearDrag.Z ?? 0.0,
                    YawDragQuadratic = waterDrag?.AngularQuadraticDrag.Z ?? 0.0
                };
            }

            var model = ResolveActiveTwinDynamicsModel(profile);
            AdaptiveControlActive = true;
            return new ControlDynamicsAdaptation(
                Enabled: true,
                MassKg: model.MassKg,
                NominalMassKg: Math.Max(0.1, profile.Physical.Mass.MassKg),
                InertiaZ: model.InertiaKgM2.Z,
                NominalInertiaZ: Math.Max(0.05, profile.Physical.Mass.InertiaKgM2.Z),
                LinearDragX: model.LinearDragBody.X,
                QuadraticDragX: model.QuadraticDragBody.X,
                LinearDragZ: model.LinearDragBody.Z,
                QuadraticDragZ: model.QuadraticDragBody.Z,
                AngularLinearDragZ: model.AngularLinearDragBody.Z,
                AngularQuadraticDragZ: model.AngularQuadraticDragBody.Z,
                RudderYawEffectivenessScale: model.RudderYawEffectivenessScale,
                HoverGravityTrimN: aerialGravity ? AerialFlightPhysics.ComputeHoverThrustN(model.MassKg) : 0.0,
                MaxPositiveHeaveN: aerialGravity ? profileMaxPosHeaveN : 0.0)
            {
                AirSurgeDragNPerMps = airDrag,
                    SurgeForceLimitN = surgeLimitN,
                    CruiseCeilingMps = aerialGravity ? profile.Safety.OperationalLimits.MaxForwardSpeedMps : 0.0,
                AirYawInertiaKgM2 = aerialGravity ? model.InertiaKgM2.Z : 0.0,
                SurgeMassKg = model.MassKg,
                SurgeDragLinear = aerialGravity ? 0.0 : model.LinearDragBody.X,
                SurgeDragQuadratic = aerialGravity ? 0.0 : model.QuadraticDragBody.X,
                YawInertiaKgM2 = model.InertiaKgM2.Z,
                YawDragLinear = aerialGravity ? 0.0 : model.AngularLinearDragBody.Z,
                YawDragQuadratic = aerialGravity ? 0.0 : model.AngularQuadraticDragBody.Z
            };
        }

        /// <summary>The turn of the vehicle as the decision predicts it: learned values where the twin may act, otherwise the profile.</summary>
        private TurnModel? BuildTurnModel()
        {
            if (_activeVehicleContext.Profile is not { } profile || profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air) return null;
            double authority = Math.Min(_controlCapability.PositiveYawAuthority, _controlCapability.NegativeYawAuthority);
            // With reduced drives the vehicle turns with what is left of them.
            if (_levelAuthority is { CanSteer: true } left && Array.Exists(_driveShares, s => s < 1)) authority = Math.Min(authority, _controlCapability.SurgeNPerYawNm > 0 ? Math.Min(-left.MinMomentNm, left.MaxMomentNm) : Math.Min(left.FreeMomentPortNm, left.FreeMomentStarboardNm));
            if (AdaptiveControlActive)
            {
                var m = ResolveActiveTwinDynamicsModel(profile);
                return new(m.MassKg, m.InertiaKgM2.Z, authority, _controlCapability.SurgeNPerYawNm, m.LinearDragBody.X, m.QuadraticDragBody.X,
                    m.LinearDragBody.Y, m.QuadraticDragBody.Y, m.AngularLinearDragBody.Z, m.AngularQuadraticDragBody.Z);
            }
            if (!profile.Simulation.EnableHydrodynamicDrag || profile.Physical.Hydrodynamics is not { Enabled: true } h) return null;
            return new(profile.Physical.Mass.MassKg, profile.Physical.Mass.InertiaKgM2.Z, authority, _controlCapability.SurgeNPerYawNm, h.LinearDrag.X, h.QuadraticDrag.X,
                h.LinearDrag.Y, h.QuadraticDrag.Y, h.AngularLinearDrag.Z, h.AngularQuadraticDrag.Z);
        }

        private TwinDynamicsOverride ResolveActiveTwinDynamicsModel(VehicleProfile profile)
        {
            if (ActiveTwinDynamicsModel is { } cached &&
                string.Equals(cached.ProfileId, profile.Identity.ProfileId, StringComparison.OrdinalIgnoreCase))
            {
                return cached;
            }

            var hydro = profile.Physical.Hydrodynamics;
            var sim = profile.Simulation;
            bool useHydroDrag = hydro is not null && hydro.Enabled && sim.EnableHydrodynamicDrag;
            var nomMass = profile.Physical.Mass.MassKg;
            var nomI = profile.Physical.Mass.InertiaKgM2;
            var nomLin = useHydroDrag && hydro is not null ? hydro.LinearDrag : Vec3.Zero;
            var nomQuad = useHydroDrag && hydro is not null ? hydro.QuadraticDrag : Vec3.Zero;
            var nomAngLin = useHydroDrag && hydro is not null ? hydro.AngularLinearDrag : Vec3.Zero;
            var nomAngQuad = useHydroDrag && hydro is not null ? hydro.AngularQuadraticDrag : Vec3.Zero;

            bool hasOverride = ReadBool(_config, "ActiveDigitalTwin:LearnedModel:Enabled", false);
            if (!hasOverride)
            {
                string nomHash = TwinDynamicsOverride.ComputeCanonicalHash(
                    profile.Identity.VehicleId, profile.Identity.ProfileId, "Fixed",
                    nomMass, nomI, nomLin, nomQuad, nomAngLin, nomAngQuad);
                ActiveTwinDynamicsModel = new TwinDynamicsOverride(
                    nomHash, "nominal_v1", "Fixed", profile.Identity.VehicleId, profile.Identity.ProfileId,
                    nomMass, nomI, nomLin, nomQuad, nomAngLin, nomAngQuad);
                return ActiveTwinDynamicsModel;
            }

            string ovVehicleId = _config["ActiveDigitalTwin:LearnedModel:VehicleId"]?.Trim() ?? string.Empty;
            string ovProfileId = _config["ActiveDigitalTwin:LearnedModel:ProfileId"]?.Trim() ?? string.Empty;
            if (!string.Equals(ovVehicleId, profile.Identity.VehicleId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(ovProfileId, profile.Identity.ProfileId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"LEARNED_MODEL_IDENTITY_MISMATCH: ActiveDigitalTwin:LearnedModel targets ({ovVehicleId}/{ovProfileId}) but active vehicle is ({profile.Identity.VehicleId}/{profile.Identity.ProfileId}).");
            }

            double ReadPos(string k, double fallback)
            {
                var raw = _config[$"ActiveDigitalTwin:LearnedModel:{k}"];
                if (string.IsNullOrWhiteSpace(raw)) return fallback;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v <= 0.0)
                    throw new InvalidOperationException($"Invalid ActiveDigitalTwin:LearnedModel:{k}='{raw}'.");
                return v;
            }
            double ReadNonNeg(string k, double fallback)
            {
                var raw = _config[$"ActiveDigitalTwin:LearnedModel:{k}"];
                if (string.IsNullOrWhiteSpace(raw)) return fallback;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v < 0.0)
                    throw new InvalidOperationException($"Invalid ActiveDigitalTwin:LearnedModel:{k}='{raw}'.");
                return v;
            }

            string arm = _config["ActiveDigitalTwin:LearnedModel:LearningArm"]?.Trim() ?? "Learned";
            string version = _config["ActiveDigitalTwin:LearnedModel:ModelVersion"]?.Trim() ?? $"{arm}_v1";
            double mass = ReadPos("MassKg", nomMass);
            var inertia = new Vec3(ReadPos("InertiaX", nomI.X), ReadPos("InertiaY", nomI.Y), ReadPos("InertiaZ", nomI.Z));
            var lin = new Vec3(ReadNonNeg("LinearDragX", nomLin.X), ReadNonNeg("LinearDragY", nomLin.Y), ReadNonNeg("LinearDragZ", nomLin.Z));
            var quad = new Vec3(ReadNonNeg("QuadraticDragX", nomQuad.X), ReadNonNeg("QuadraticDragY", nomQuad.Y), ReadNonNeg("QuadraticDragZ", nomQuad.Z));
            var angLin = new Vec3(ReadNonNeg("AngularLinearDragX", nomAngLin.X), ReadNonNeg("AngularLinearDragY", nomAngLin.Y), ReadNonNeg("AngularLinearDragZ", nomAngLin.Z));
            var angQuad = new Vec3(ReadNonNeg("AngularQuadraticDragX", nomAngQuad.X), ReadNonNeg("AngularQuadraticDragY", nomAngQuad.Y), ReadNonNeg("AngularQuadraticDragZ", nomAngQuad.Z));
            double sailScale = ReadPos("SailDriveEfficiencyScale", 1.0);
            double rudScale = ReadPos("RudderYawEffectivenessScale", 1.0);

            string computedHash = TwinDynamicsOverride.ComputeCanonicalHash(
                ovVehicleId, ovProfileId, arm, mass, inertia, lin, quad, angLin, angQuad, sailScale, rudScale);
            string expectedHash = _config["ActiveDigitalTwin:LearnedModel:ModelHashSha256"]?.Trim() ?? computedHash;
            if (!string.Equals(expectedHash, computedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"LEARNED_MODEL_HASH_MISMATCH: expected '{expectedHash}' != computed '{computedHash}'.");
            }

            ActiveTwinDynamicsModel = new TwinDynamicsOverride(
                computedHash, version, arm, ovVehicleId, ovProfileId,
                mass, inertia, lin, quad, angLin, angQuad, sailScale, rudScale);
            return ActiveTwinDynamicsModel;
        }

        private double? ReadSimulatedWindNorthMps()
        {
            if (DynamicWindNorthOverride is { } dynWind && double.IsFinite(dynWind) && Math.Abs(dynWind) <= 30.0)
                return dynWind;
            return double.TryParse(_config["Simulation:WindNorthMps"], NumberStyles.Float, CultureInfo.InvariantCulture, out var north) &&
                double.IsFinite(north) && Math.Abs(north) <= 30 ? north : null;
        }

        private PhysicsOptions ApplySailEnvironment(
            SimulationActuationResult gated,
            ref Vec3 force,
            ref Vec3 torque,
            out SailboatDynamicsEvaluation? sailEvaluation)
        {
            sailEvaluation = null;
            if (!_runtime.SimMode ||
                _activeVehicleContext.Profile is not { } p || p.Actuation.HasAnyActiveThruster ||
                !p.Actuation.HasSailAuthority || !p.Actuation.HasRudderAuthority)
                return _physics;
            if (ReadSimulatedWindNorthMps() is not { } north)
                return _physics;
            LastWindNorthMps = north;
            var baseSpec = SailboatPhysicalSpec.FromProfile(p);
            double sailEffScale = ReadBoundedScale(_config, "Simulation:HiddenPlant:SailEfficiencyScale", 0.25, 3.0);
            double rudderEffScale = ReadBoundedScale(_config, "Simulation:HiddenPlant:RudderEfficiencyScale", 0.25, 3.0);
            double linDragScale = ReadBoundedScale(_config, "Simulation:HiddenPlant:LinearDragScale", 0.1, 10.0);
            var hiddenSpec = baseSpec with
            {
                MassKg = _physics.MassKg,
                SailAreaM2 = baseSpec.SailAreaM2 * sailEffScale,
                RudderAreaM2 = baseSpec.RudderAreaM2 * rudderEffScale,
                HullSurgeDragLinear = baseSpec.HullSurgeDragLinear * linDragScale
            };
            var model = new SailboatDynamicsModel(hiddenSpec);
            var state = RigidBody6DofState.FromVehicleState(_state);
            // Only the final gated request can deflect the virtual rudder. Wind and passive drift persist at neutral.
            // When external hydrust-host is active, rudder authority requires non-faulted, non-neutralized HR/2 ACK.
            bool rudderAuthorized = gated.Mode == "AUTO" && (
                _externalHydRustExecutor is null
                    ? gated.Reason is "ACTUATOR_COMMAND_APPLIED" or "ACTUATOR_OUTPUT_HELD"
                    : gated.Reason is "HYDRUST_HOST_APPLIED" or "HYDRUST_OUTPUT_HELD"
                      && _actuationGate.LastExternalHydRustResult is { Succeeded: true, FaultLatched: false, Neutralized: false });
            var yawRequest = rudderAuthorized ? gated.LimitReport.Output.Tz : 0;
            double rudderDeflDeg = Math.Clamp(yawRequest * 5, -35, 35);
            LastSailRudderDeflectionDeg = rudderDeflDeg;
            double curE = DynamicCurrentEastOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentEastMps");
            double curN = DynamicCurrentNorthOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps");
            var eval = model.ComputeWrench(state, new Vec3(0, north, 0), 40, rudderDeflDeg, new Vec3(curE, curN, 0.0));
            sailEvaluation = eval;
            var wrench = eval.WrenchWorld;
            force = _state.Orientation.WorldToBody(wrench.ForceWorldN);
            torque = wrench.TorqueBodyNm;
            // The sail model has already applied hull, keel and yaw damping.
            return _physics with { LinearDragBody = Vec3.Zero, QuadraticDragBody = Vec3.Zero,
                AngularLinearDragBody = Vec3.Zero, AngularQuadraticDragBody = Vec3.Zero };
        }

        private void ApplyEnvironmentalDisturbance(
            ref Vec3 forceBody,
            out EnvironmentalDisturbanceStepBreakdown disturbanceBreakdown)
        {
            disturbanceBreakdown = default;
            if (!_runtime.SimMode)
                return;

            GroundTirePhysics.GroundTireForceBreakdown? groundBreakdown = null;
            AerialFlightPhysics.AerialFlightForceBreakdown? aerialBreakdown = null;
            Vec3 flowDisturbanceBody = Vec3.Zero;

            // Ground vehicle tire physics: lateral cornering grip resists unphysical sideways ice-skating,
            // while terrain wheel-slip factor (e.g. gravel/mud patches) degrades both tractive and lateral tire grip.
            double slip = Math.Clamp(DynamicGroundSlipFactor, 0.0, 0.75);
            bool isGroundMedium = _activeVehicleContext.DigitalTwinView?.Simulation.Medium ==
                Hydronom.Core.Simulation.Environment.SimMediumKind.Ground;
            if (isGroundMedium)
            {
                var velBody = _state.Orientation.WorldToBody(_state.LinearVelocity);
                double rollCrr = ReadDoubleOrZero(_config, "Simulation:GroundRollingResistanceCoeff");
                var gb = GroundTirePhysics.ComputeDetailed(forceBody, velBody, slip, _physics.MassKg, rollCrr, _world.GravityMps2);
                groundBreakdown = gb;
                forceBody = gb.NetForceBodyN;
            }
            else if (slip > 1e-6)
            {
                forceBody = new Vec3(forceBody.X * (1.0 - slip), forceBody.Y * (1.0 - slip), forceBody.Z);
            }

            bool isAerialFlight =
                _activeVehicleContext.DigitalTwinView?.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air &&
                ReadBool(_config, "Simulation:EnableAerialFlightPhysics", true);
            if (isAerialFlight)
            {
                var ab = AerialFlightPhysics.ComputeDetailed(
                    forceBody,
                    _state.Orientation,
                    _state.LinearVelocity,
                    _physics.MassKg,
                    _activeVehicleContext.Profile?.Physical.Hydrodynamics?.LinearDrag);
                aerialBreakdown = ab;
                forceBody = ab.NetForceBodyN;
            }

            double currentEast = DynamicCurrentEastOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentEastMps");
            double currentNorth = DynamicCurrentNorthOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps");
            if (Math.Abs(currentEast) > 1e-6 || Math.Abs(currentNorth) > 1e-6)
            {
                // Equivalent opposing hydrodynamic/aerodynamic flow drag on body frame from ambient current/wind.
                var flowWorld = new Vec3(currentEast, currentNorth, 0.0);
                var flowBody = _state.Orientation.WorldToBody(flowWorld);
                var drag = _physics.LinearDragBody;
                // Aerial profiles with hydro drag disabled still feel aerodynamic wind drag scaled by cross-sectional factor.
                double effDragX = drag.X > 1e-3 ? drag.X : 1.5;
                double effDragY = drag.Y > 1e-3 ? drag.Y : 2.0;
                flowDisturbanceBody = new Vec3(flowBody.X * effDragX, flowBody.Y * effDragY, 0.0);
                forceBody = new Vec3(
                    forceBody.X + flowDisturbanceBody.X,
                    forceBody.Y + flowDisturbanceBody.Y,
                    forceBody.Z);
            }

            if (_externalForceWorldN.Length > 0.0)
                forceBody += _state.Orientation.WorldToBody(_externalForceWorldN);

            disturbanceBreakdown = new EnvironmentalDisturbanceStepBreakdown(
                GroundTire: groundBreakdown,
                AerialFlight: aerialBreakdown,
                FlowDisturbanceBodyN: flowDisturbanceBody,
                WaterCurrentWorldMps: new Vec3(currentEast, currentNorth, 0.0),
                GroundSlipFactor: slip);
        }

        private static double ReadDoubleOrZero(Microsoft.Extensions.Configuration.IConfiguration config, string key) =>
            double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
                ? value
                : 0.0;

        public PredictiveMotionTargetProposal? LastSilProposal { get; private set; }
        /// <summary>Why this tick has no predictive proposal. Null when it has one.</summary>
        public string? SilProposalSkipped { get; private set; }
        public PredictiveMotionTargetProposal? LatestSilProposal { get; private set; }

        /// <summary>
        /// The forecast runs the controller that really drives the vehicle, step by step, on the model of the twin. Null when wind drives the vehicle:
        /// its propulsion is not in the model of the twin, so there is nothing to follow.
        /// </summary>
        private Func<RigidBody6DofState, RolloutAction>? PredictedControl(ControlIntent intent, VehicleProfile profile, TwinDynamicsOverride model)
        {
            if (!profile.Actuation.HasAnyActiveThruster) return null;
            var control = new Hydronom.Core.Modules.Control.PlatformControlModule { Explains = false, CompensatesDrift = _controlModule.CompensatesDrift };
            control.AssumeDrift(_controlModule.DriftWorldMps);
            var dynamics = BuildControlDynamicsAdaptation();
            control.SetDynamicsModel(dynamics);
            control.SetCapabilityProfile(_controlCapability);
            double weightN = dynamics.HoverGravityTrimN > 0.0 ? AerialFlightPhysics.ComputeHoverThrustN(model.MassKg) : 0.0;
            return state =>
            {
                var c = control.Update(intent, state.ToVehicleState(), 0.05).Command;
                if (weightN <= 0.0) return new RolloutAction(new Vec3(c.Fx, c.Fy, c.Fz), new Vec3(c.Tx, c.Ty, c.Tz));
                // The model of the twin has water drag only, so weight and air drag are added here.
                double forward = state.Orientation.WorldToBody(state.LinearVelocityWorldMps - control.DriftWorldMps).X;
                return new RolloutAction(new Vec3(c.Fx, c.Fy, c.Fz), new Vec3(c.Tx, c.Ty, c.Tz),
                    state.Orientation.WorldToBody(new Vec3(0, 0, -weightN)) + new Vec3(-dynamics.AirSurgeDragNPerMps * forward, 0, 0));
            };
        }

        /// <summary>The twin only advises. When its forecast fails, the vehicle goes on with its own plan, and the telemetry names the fault.</summary>
        private ControlIntent AdviseFromTwin(ControlIntent intent, VehicleState estimate, DecisionStateProvenanceRecord source)
        {
            try { return EvaluateSilReserve(intent, estimate, source); }
            catch (Exception e)
            {
                LastSilProposal = null;
                SilProposalSkipped = $"TWIN_FAULT:{e.GetType().Name}: {e.Message}";
                return intent;
            }
        }

        // Isolated SIL energy-reserve evaluation. Preserves EstimatedOnly (zero truth reads), SimMode,
        // Mock motor controller (zero physical I/O), and routes decisions strictly through high-level ControlIntent
        // -> Decision -> Control -> SafetyLimiter -> SimulationActuationGate -> (optional external hydrust-host).
        private ControlIntent EvaluateSilReserve(ControlIntent intent, VehicleState estimate, DecisionStateProvenanceRecord source)
        {
            ControlIntent Skip(string reason) { SilProposalSkipped = reason; return intent; }

            bool sensorSourceAllowed = _config["SensorSource:Type"] == "None" ||
                (string.Equals(_config["SensorSource:Type"], "TcpJson", StringComparison.OrdinalIgnoreCase) &&
                 !ReadBool(_config, "SensorSource:PreferExternal", true));
            if (!_runtime.SimMode || _runtime.AllowExternalPoseOverrideInSim || !sensorSourceAllowed || _config["MotorController:Type"] != "Mock")
                return Skip("NOT_AN_ISOLATED_SIMULATION");
            if (_dualStateSources.Policy != DecisionStateSourcePolicy.EstimatedOnly || source.DecisionTruthReadCount != 0) return Skip("DECISIONS_MAY_READ_TRUTH");
            if (!source.Accepted || source.EstimationRevision is null) return Skip(source.Rejection is { } why ? $"ESTIMATE_{why}" : source.ReasonCode);
            if (_activeVehicleContext.Profile is not { } profile) return Skip("NO_VEHICLE_PROFILE");
            if (_digitalTwinSession?.Mode is not (TwinModeV1.PredictiveAdvisory or TwinModeV1.Shadow or TwinModeV1.ReplayReadOnly)) return Skip("TWIN_OFF");
            if (_runtimeTelemetryRuntime?.Pipeline.StateStore is not { AcceptedUpdateCount: > 0 } store) return Skip("NO_ACCEPTED_ESTIMATE");
            if (intent.Kind != ControlIntentKind.Navigate) return Skip("NOT_NAVIGATING");

            double energy;
            if (CurrentBatteryWhOverride is { } liveBattery && double.IsFinite(liveBattery) && liveBattery > 0.0)
            {
                energy = liveBattery;
            }
            else if (!double.TryParse(_config["ActiveDigitalTwin:SilEnergyWh"], NumberStyles.Float,
                         CultureInfo.InvariantCulture, out energy) || !double.IsFinite(energy) || energy <= 0)
            {
                return Skip("BATTERY_UNKNOWN");
            }

            bool allowWithObstacles = ReadBool(_config, "ActiveDigitalTwin:AllowRolloutWithObstacles", false);
            if (!allowWithObstacles && _loopWorld.ActiveObjects.Any(o => o.IsBlocking || o.IsObstacleLike))
                return Skip("OBSTACLES_PRESENT");

            if (ReadBool(_config, "ActiveDigitalTwin:SimulateUnavailable", false))
                return Skip("TWIN_UNAVAILABLE");
            if (ReadBool(_config, "ActiveDigitalTwin:SimulateFault", false))
                throw new InvalidOperationException("Simulated twin fault.");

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

            double currentEast = DynamicCurrentEastOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentEastMps");
            double currentNorth = DynamicCurrentNorthOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps");
            // A vehicle that observes its drift forecasts with that. The flow of the simulated world is truth and stays out of the decision.
            var envFlowWorld = _controlModule.CompensatesDrift ? _controlModule.DriftWorldMps : new Vec3(currentEast, currentNorth, 0.0);
            double disturbanceSpeed = envFlowWorld.Length;

            // Load the active Digital Twin dynamics model (nominal for Fixed, learned for Passive/Active).
            // Simulator hidden plant _physics is NEVER touched; ONLY the Digital Twin prediction model updates!
            var activeTwinModel = ResolveActiveTwinDynamicsModel(profile);
            double nomMass = Math.Max(0.1, profile.Physical.Mass.MassKg);
            double nomIz = Math.Max(0.05, profile.Physical.Mass.InertiaKgM2.Z);
            double massRatio = Math.Clamp(activeTwinModel.MassKg / nomMass, 0.25, 3.0);
            double inertiaRatio = Math.Clamp(activeTwinModel.InertiaKgM2.Z / nomIz, 0.25, 3.0);
            double vDes = Math.Clamp(intent.DesiredForwardSpeedMps, 0.0, profile.Simulation.MaxSimulationSpeedMps);
            var nomHydro = profile.Physical.Hydrodynamics;
            bool useNomHydro = nomHydro is not null && nomHydro.Enabled && profile.Simulation.EnableHydrodynamicDrag;
            double nomDragDenom = useNomHydro && nomHydro is not null
                ? Math.Max(0.5, nomHydro.LinearDrag.X + nomHydro.QuadraticDrag.X * vDes)
                : 0.0;
            double dragRatio = nomDragDenom > 0.0
                ? Math.Clamp((activeTwinModel.LinearDragBody.X + activeTwinModel.QuadraticDragBody.X * vDes) / nomDragDenom, 0.25, 3.0)
                : massRatio;
            // Equals exact 1.0 when activeTwinModel == nominal (preserves existing baseline tests bit-for-bit!).
            double effectiveDragMassFactor = 0.55 * dragRatio + 0.45 * massRatio;

            // Physics-grounded energy prediction incorporating active Digital Twin dynamics + ambient flow burden.
            var headingError = Math.IEEERemainder(intent.TargetHeadingDeg - estimate.Orientation.YawDeg, 360);
            var yawBase = Math.Clamp(headingError / 10, -4, 4);
            double yaw = profile.Actuation.HasAnyActiveThruster
                ? yawBase * inertiaRatio
                : yawBase * (inertiaRatio / Math.Clamp(activeTwinModel.RudderYawEffectivenessScale, 0.25, 3.0));
            double disturbancePenaltyN = profile.Actuation.HasAnyActiveThruster ? disturbanceSpeed * 12.0 * dragRatio : 0.0;
            var surge = profile.Actuation.HasAnyActiveThruster
                ? Math.Min(20, intent.DesiredForwardSpeedMps * 10) * effectiveDragMassFactor + disturbancePenaltyN
                : 0;
            double heave = 0.0;
            if (profile.Actuation.HasVerticalAuthority && Math.Abs(intent.TargetPosition.Z - estimate.Position.Z) > 0.25)
            {
                double nomHeaveD = useNomHydro && nomHydro is not null ? Math.Max(0.5, nomHydro.LinearDrag.Z) : 1.0;
                double heaveRatio = useNomHydro ? Math.Clamp(activeTwinModel.LinearDragBody.Z / nomHeaveD, 0.25, 3.0) : massRatio;
                heave = Math.Clamp((intent.TargetPosition.Z - estimate.Position.Z) * 4.0, -10.0, 10.0) * (0.5 * heaveRatio + 0.5 * massRatio);
            }
            double hotelW = AvionicsPowerW(profile.Sensors.Sensors.Count(s => s.IsEnabled));
            bool enableEcoCruise = ReadBool(_config, "ActiveDigitalTwin:EnableEcoCruise", false);
            var reference = new RolloutCandidateHypothesis("track", true, new Vec3(surge, 0, heave), new Vec3(0, 0, yaw), SteeringPowerWPerNm: 5)
                { Act = PredictedControl(intent, profile, activeTwinModel), HotelPowerW = hotelW };
            var ecoCruise = new RolloutCandidateHypothesis("eco_cruise", false, new Vec3(surge * 0.55, 0, heave * 0.70), new Vec3(0, 0, yaw), SteeringPowerWPerNm: 5)
                { Act = PredictedControl(intent with { DesiredForwardSpeedMps = Math.Max(0.25, intent.DesiredForwardSpeedMps * 0.55) }, profile, activeTwinModel), HotelPowerW = hotelW };
            var coast = new RolloutCandidateHypothesis("hold", false, Vec3.Zero, Vec3.Zero) { HotelPowerW = hotelW };
            var options = enableEcoCruise
                ? new[] { reference, ecoCruise, coast }
                : new[] { reference, coast };
            var state = RigidBody6DofState.FromVehicleState(estimate);
            var observed = store.Current.TimestampUtc;
            double minReserveWh = double.TryParse(_config["ActiveDigitalTwin:MinRemainingEnergyWh"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsedMinRes) && double.IsFinite(parsedMinRes) && parsedMinRes >= 0.0
                ? parsedMinRes
                : 10.0;
            var manifest = new PredictiveRolloutEngine().EvaluateRollouts(profile, state, envFlowWorld, uncertaintyStdM,
                energy, options, null, new PredictiveRolloutBudget(DeadlineBudgetMs: deadlineMs, MinRemainingEnergyWh: minReserveWh),
                dynamicsOverride: activeTwinModel);
            LastPredictedTrackEnergyWh = manifest.Candidates.FirstOrDefault(c => c.IsReferencePlan)?.PredictedEnergyWh ?? 0.0;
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
            double? injectedDelaySec = null;
            if (double.TryParse(_config["ActiveDigitalTwin:ObservedAgeBiasMs"], NumberStyles.Float,
                CultureInfo.InvariantCulture, out var ageBiasMs) && double.IsFinite(ageBiasMs) && ageBiasMs > 0)
            {
                injectedDelaySec = ageBiasMs / 1000.0;
                stateAgeSec += injectedDelaySec.Value;
            }

            LastSilProposal = new PredictiveDecisionIntegrator().SelectHighLevelTarget(
                decisionMode, dataDomain, reference, options, manifest,
                _tasks.Revision, _loopTask.Revision, _runtimeWorldModel.Capture().Revision, _loopWorld.Revision,
                stateAgeSec, maxStateAgeSec) with { ObservationUtc = observed, EstimateRevision = source.EstimationRevision, InjectedDelaySeconds = injectedDelaySec };
            SilProposalSkipped = null;
            LatestSilProposal = LastSilProposal;
            if (!LastSilProposal.CanEmitLiveCommand || !LastSilProposal.CausallyChangedFromReference)
                return intent;

            if (LastSilProposal.SelectedCandidateId == ecoCruise.CandidateId)
            {
                return intent with
                {
                    DesiredForwardSpeedMps = Math.Max(0.25, intent.DesiredForwardSpeedMps * 0.55),
                    Reason = "SIL_ECO_CRUISE_SPEED"
                };
            }
            if (LastSilProposal.SelectedCandidateId != coast.CandidateId)
                return intent;
            return intent with {
                Kind = ControlIntentKind.HoldPosition, TargetPosition = estimate.Position,
                TargetHeadingDeg = estimate.Orientation.YawDeg, HoldHeading = true,
                DesiredForwardSpeedMps = 0, Reason = "SIL_ENERGY_RESERVE"
            };
        }
    }
}

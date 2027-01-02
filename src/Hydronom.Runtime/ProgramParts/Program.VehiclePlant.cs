using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Simulation.Dynamics;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        private VehiclePlant? _plant;
        private bool _plantNoticed;

        /// <summary>What the shared world says about the surroundings of this vehicle. Null outside a fleet: then the settings of the scenario describe them. Only the simulated body reads it.</summary>
        public PlantSurroundings? SharedSurroundings { get; set; }

        /// <summary>Everything that acted on the simulated body in the last step.</summary>
        public PlantStepReport? LastPlantStep { get; private set; }

        /// <summary>Three of the four switches at the feet are pressed: it stands, also where the ground is high above the level of the sea.</summary>
        internal bool StandsOnItsGear => LastPlantStep is { } feet && feet.FeetOnGround + feet.FeetOnDeck >= 3;

        internal double GroundZ { set => _controlModule.GroundZ = value; }
        internal Hydronom.Core.Modules.Control.HoverGoal? Hover { set => _controlModule.Hover = value; }
        /// <summary>Motion of the water or the air as the control has found it from its own push and the speed over ground.</summary>
        internal Vec3 DriftWorldMps => _controlModule.DriftWorldMps;

        /// <summary>The simulated body. Its mass and drag are those of <see cref="_physics"/>, which may differ on purpose from what the vehicle believes about itself.</summary>
        private VehiclePlant Plant
        {
            get
            {
                if (_plant is not null) return _plant;
                var p = _physics;
                VehiclePlantModel model;
                if (_activeVehicleContext.Profile is { } profile)
                {
                    model = VehiclePlantProfile.Model(profile, p.MassKg, p.Inertia, p.LinearDragBody, p.QuadraticDragBody, p.AngularLinearDragBody, p.AngularQuadraticDragBody, _world.GravityMps2, _world.WaterDensityKgM3, p.AddedVolumeM3);
                    if (model.Medium == PlantMedium.Air && !ReadBool(_config, "Simulation:EnableAerialFlightPhysics", true))
                        model = model with { Medium = PlantMedium.Underwater, LinearDragBody = p.LinearDragBody, QuadraticDragBody = p.QuadraticDragBody, Gear = null };
                    // The sail model brings the drag, the heeling force and the righting moment of its hull itself.
                    if (IsSailDriven(profile))
                        model = model with
                        {
                            LinearDragBody = Vec3.Zero, QuadraticDragBody = Vec3.Zero, AngularLinearDragBody = new(0, p.AngularLinearDragBody.Y, 0), AngularQuadraticDragBody = Vec3.Zero,
                            Hull = model.Hull! with { TransverseGmM = 0 }
                        };
                }
                else
                    model = new(PlantMedium.Underwater, p.MassKg, p.Inertia, Vec3.Zero, p.LinearDragBody, p.QuadraticDragBody, p.AngularLinearDragBody, p.AngularQuadraticDragBody, SpeedEnvelopeMps: p.MaxSyntheticLinearSpeed, GravityMps2: _world.GravityMps2);
                return _plant = new(model);
            }
        }

        private bool IsSailDriven(Hydronom.Core.Vehicles.VehicleProfile p) =>
            !p.Actuation.HasAnyActiveThruster && p.Actuation.HasSailAuthority && p.Actuation.HasRudderAuthority && ReadSimulatedWindNorthMps() is not null;

        private PlantSurroundings Surroundings()
        {
            if (SharedSurroundings is { } shared) return shared with { ExternalForceWorldN = shared.ExternalForceWorldN + _externalForceWorldN };
            var flow = new Vec3(DynamicCurrentEastOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentEastMps"), DynamicCurrentNorthOverride ?? ReadDoubleOrZero(_config, "Simulation:CurrentNorthMps"), 0);
            var ground = Plant.Model.Medium switch
            {
                PlantMedium.Air => new GroundPlane(0, 0, _world.SurfaceZ, Friction: GearFriction),
                PlantMedium.Ground => new GroundPlane(0, 0, _world.SurfaceZ, ReadDoubleOrZero(_config, "Simulation:GroundSlopeEast"), ReadDoubleOrZero(_config, "Simulation:GroundSlopeNorth"),
                    DryGroundFriction * (1 - Math.Clamp(DynamicGroundSlipFactor, 0, GroundTirePhysics.MaxSlipFactor)), ReadDoubleOrZero(_config, "Simulation:GroundRollingResistanceCoeff")),
                // The bottom that the simulated DVL measures. World:FloorZ is only the frame of the old zone model and lies at 2 m unless a scenario sets it.
                _ => new GroundPlane(0, 0, SimulatedSeabedZ, Friction: 0.5)
            };
            return new() { FlowWorldMps = flow, SurfaceZ = _world.SurfaceZ, Ground = ground, ExternalForceWorldN = _externalForceWorldN };
        }

        /// <summary>Assumed grip of a profiled tyre on dry compacted ground.</summary>
        private const double DryGroundFriction = 0.7;

        /// <summary>Moves the simulated body by one step. Nothing happens when a pose from outside the Runtime moved the vehicle, or without simulation.</summary>
        private bool StepPlant(Vec3 forceBody, Vec3 torqueBody, double dt, bool externalApplied, out VehicleState next, out EnvironmentalDisturbanceStepBreakdown acted, out VehicleState.MarineIntegrationDiagnostics integration)
        {
            (next, acted, integration) = (_state, default, default);
            if (!_runtime.SimMode || !_runtime.UseSyntheticStateWhenNoExternal || externalApplied) return false;
            if (!_state.IsFinite || !(_state with { LinearForce = forceBody, AngularTorque = torqueBody }).IsFinite || !double.IsFinite(dt) || dt <= 0)
                throw new InvalidOperationException("Invalid synthetic physics input.");
            if (!_plantNoticed)
            {
                Console.WriteLine($"[STATE] The simulated vehicle body is active: {Plant.Model.Medium}, {Plant.Model.MassKg:F1} kg.");
                _plantNoticed = true;
            }
            var around = Surroundings();
            var o = _state.Orientation;
            next = Plant.Step(_state with { LinearForce = o.BodyToWorld(forceBody), AngularTorque = torqueBody }, forceBody, torqueBody, dt, around, out var step);
            LastPlantStep = step;
            if (Plant.Model is { Hull: null, Medium: PlantMedium.Underwater })
                next = ApplyEnvironmentAwareSyntheticPhysicsPostStep(next, _physics, _world, _runtime.LogVerbose, _loopState.TickIndex);

            var medium = Plant.Model.Medium;
            Vec3 Body(Vec3 world) => o.WorldToBody(world);
            var model = Plant.Model;
            var still = VehiclePlant.DragBody(o, _state.LinearVelocity, Vec3.Zero, model.LinearDragBody, model.QuadraticDragBody);
            var flowing = VehiclePlant.DragBody(o, _state.LinearVelocity, around.FlowWorldMps, model.LinearDragBody, model.QuadraticDragBody);
            GroundTirePhysics.GroundTireForceBreakdown? tyres = null;
            AerialFlightPhysics.AerialFlightForceBreakdown? air = null;
            var drag = step.DragWorldN;
            double loss = step.DragLossJ;
            if (medium == PlantMedium.Ground)
            {
                var push = Body(step.TractionWorldN);
                double along = Body(_state.LinearVelocity).X, rolling = Math.Abs(along) > 1e-2 ? step.RollingLossJ / dt / along : 0;
                tyres = new(new(push.X, 0, push.Z), new(0, push.Y, 0), new(-rolling, 0, 0), Body(step.NetForceWorldN), step.RollingLossJ / dt, step.SlidingLossJ / dt, around.Ground is { } g ? g.Friction / DryGroundFriction : 0);
            }
            else if (medium == PlantMedium.Air)
            {
                air = new(forceBody, Body(step.GravityWorldN), Body(drag), Body(step.NetForceWorldN), loss / dt);
                (drag, loss) = (Vec3.Zero, 0);
            }
            acted = new(tyres, air, flowing - still, around.FlowWorldMps, Math.Clamp(DynamicGroundSlipFactor, 0, GroundTirePhysics.MaxSlipFactor), step);
            integration = new("VehiclePlantRK4", dt, step.SubSteps, step.InitialForceWorldN, step.InitialTorqueBodyNm, step.ActuatorForceWorldN + step.ExternalForceWorldN + step.GravityWorldN + step.BuoyancyWorldN, drag,
                step.NetForceWorldN, step.ActuatorTorqueBodyNm + step.RestoringTorqueBodyNm, step.DampingTorqueBodyNm, step.NetTorqueBodyNm, loss, step.ActuatorWorkJ);
            return true;
        }
    }
}

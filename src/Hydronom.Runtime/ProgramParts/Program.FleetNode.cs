using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.AI.SystemId;
using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Planning.Dynamic;
using Hydronom.Core.State;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Fleet;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Runs this Runtime as one member of a fleet in a shared simulated world (<c>--fleet-node &lt;config.json&gt;</c>). Each line on the standard input is one step of
    /// 50 ms with what the world does to the vehicle; each line on the output is the answer. The autonomy is the same <see cref="RuntimeAutonomyHost"/> as everywhere.
    /// </summary>
    private static async Task<int> RunFleetNodeAsync(string configPath)
    {
        var pipe = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false), 1 << 16) { AutoFlush = false };
        using var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false), false, 1 << 16);
        Console.SetOut(Console.Error);
        try
        {
            var c = JsonSerializer.Deserialize<FleetNodeConfigV1>(await File.ReadAllTextAsync(configPath)) ?? throw new InvalidDataException("Empty fleet node config");
            var profile = new VehicleProfileJsonLoader().LoadProfilesFromRoot(c.ProfilesRoot, failOnInvalid: false).Single(p => p.Identity.ProfileId == c.ProfileId);
            if (profile.Identity.VehicleId != c.VehicleId) throw new InvalidDataException($"Profile belongs to {profile.Identity.VehicleId}, not to {c.VehicleId}");
            var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
            var config = new ConfigurationBuilder().AddInMemoryCollection(FleetSettings(c, profile)).Build();
            await using var host = new RuntimeAutonomyHost(config, clock, AppContext.BaseDirectory, startNetworkServers: false);
            await host.InitializeAsync();
            if (host.ActiveVehicleContext.ProfileId != c.ProfileId || !host.CommandServer.TryArmDirect()) throw new InvalidOperationException("Fleet node initialization rejected");
            var body = new FleetBody(host, clock, c, profile);
            var agent = new FleetVehicleAgent(body, FleetBody.AbilityOf(profile, c), c) { TwinActs = c.TwinMode == "PredictiveAdvisory", TwinComputes = c.TwinMode is "Shadow" or "PredictiveAdvisory", LearnedRatesAct = c.LearningMode == "Active" };
            body.Agent = agent;
            await pipe.WriteLineAsync(JsonSerializer.Serialize(new FleetNodeReportV1(0, c.Start, new(0, 0, 0), 0, 0, c.StartYawDeg)));
            await pipe.FlushAsync();
            while (await input.ReadLineAsync() is { } line)
            {
                var step = JsonSerializer.Deserialize<FleetNodeStepV1>(line) ?? throw new InvalidDataException("Empty step");
                if (step.Stop) break;
                await pipe.WriteLineAsync(JsonSerializer.Serialize(await body.StepAsync(step)));
                await pipe.FlushAsync();
            }
            if (body.Learn() is { } learned) await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, $"learning-{c.VehicleId}.json"), learned);
            return 0;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync(e.ToString());
            await pipe.WriteLineAsync(JsonSerializer.Serialize(new FleetNodeReportV1(-1, new(0, 0, 0), new(0, 0, 0), 0, 0, 0) { Error = e.Message }));
            await pipe.FlushAsync();
            return 1;
        }
    }

    private static Dictionary<string, string?> FleetSettings(FleetNodeConfigV1 c, VehicleProfile profile)
    {
        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        var s = new Dictionary<string, string?>
        {
            ["VehicleProfile:Enabled"] = "true", ["VehicleProfile:ProfilesRoot"] = c.ProfilesRoot, ["VehicleProfile:ProfileId"] = c.ProfileId,
            ["VehicleProfile:VehicleId"] = c.VehicleId, ["VehicleProfile:SensorSource"] = "Profile",
            ["Simulation:Mode"] = "Sim", ["Simulation:AllowExternalPoseOverride"] = "false", ["SensorSource:Type"] = "None", ["ScenarioRuntime:Enabled"] = "false",
            ["MotorController:Type"] = "Mock", ["AI:Provider"] = "disabled", ["World:FloorZ"] = "-60",
            ["Runtime:TickMs"] = "50", ["Runtime:DecisionStateMode"] = "EstimatedOnly", ["Runtime:EnforceMissionObservability"] = "true", ["Runtime:Cognition:Enabled"] = "false",
            ["Runtime:TelemetrySummary:Enabled"] = "true", ["Runtime:TelemetrySummary:Every"] = "1", ["Runtime:TelemetrySummary:VehicleId"] = c.VehicleId, ["Runtime:TelemetrySummary:RuntimeId"] = $"runtime-{c.VehicleId}",
            ["Runtime:TelemetrySummary:RandomSeed"] = c.Seed.ToString(CultureInfo.InvariantCulture), ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
            ["Simulation:Start:Enabled"] = "true", ["Simulation:Start:X"] = N(c.Start.X), ["Simulation:Start:Y"] = N(c.Start.Y), ["Simulation:Start:Z"] = N(c.Start.Z), ["Simulation:Start:YawDeg"] = N(c.StartYawDeg),
            ["Planning:DesiredCruiseSpeedMps"] = N(c.CruiseMps), ["Planning:MaxPlanSpeedMps"] = N(c.CruiseMps * (c.Land is not null && profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air ? Hydronom.Runtime.Fleet.FleetVehicleSettings.HurryShare : 1.05)), ["Planning:SafetyMarginMeters"] = "3.5", ["Control:EstimateDriveHealth"] = "true", ["Control:CompensateDrift"] = "true", ["Control:SurgeForceShare"] = N(c.SurgeForceShare),
            ["ActiveDigitalTwin:Mode"] = c.TwinMode, ["ActiveDigitalTwin:SilEnergyWh"] = N(c.BatteryWh),
            // The forecast must not depend on the load of the computer that runs the simulation.
            ["ActiveDigitalTwin:RolloutDeadlineMs"] = "2000", ["ActiveDigitalTwin:AllowRolloutWithObstacles"] = "true", ["ActiveDigitalTwin:EnableEcoCruise"] = "true",
            ["ActiveDigitalTwin:MinRemainingEnergyWh"] = N(c.BatteryWh * profile.Safety.OperationalLimits.MinBatteryPercent / 100),
            ["Execution:HydRustHost:Enabled"] = "true", ["Execution:HydRustHost:ExecutablePath"] = c.HydRustHostPath, ["Execution:HydRustHost:ExecutorId"] = ("hx-" + c.VehicleId)[..Math.Min(16, c.VehicleId.Length + 3)],
            ["Execution:HydRustHost:LocalVirtualArm"] = "true", ["Execution:HydRustHost:StepBudgetUs"] = "4000", ["Execution:HydRustHost:ReadTimeoutMs"] = "15000",
            ["Execution:HydRustHost:SessionId"] = c.SessionId.ToString(CultureInfo.InvariantCulture), ["Execution:HydRustHost:SessionEpoch"] = "1"
        };
        // In a river the water changes from place to place. A drive must not be blamed for that.
        if (c.Land is not null) s["Control:FlowChangeMps"] = "0.1";
        foreach (var (key, value) in c.Settings ?? []) s[key] = value;
        return s;
    }

    /// <summary>Connects the fleet agent with the autonomy host, and keeps the energy account of the vehicle.</summary>
    private sealed partial class FleetBody : IFleetVehicleBody
    {
        // Assumptions of the energy account, not measurements: an embedded computer, a twin and a learner as extra load on it.
        private const double ComputeW = 6, TwinW = 1.5, LearningW = 0.8, RfJoulesPerByte = 0.0004, AcousticJoulesPerByte = 0.09;
        /// <summary>Wander of a receiver with satellite corrections but no base station.</summary>
        private const double GnssNoiseM = 0.4;
        /// <summary>A small attitude sensor after its calibration: what is left of the error of the compass, constant for a run, and its noise.</summary>
        private const double HeadingBiasStdDeg = 0.7, HeadingNoiseDeg = 0.15;
        private readonly RuntimeAutonomyHost _host;
        private readonly DeterministicSimulationClock _clock;
        private readonly FleetNodeConfigV1 _config;
        private readonly SilEnergyMeter _meter;
        private readonly VehicleProfile _profile;
        private readonly List<SystemIdObservationSample> _samples = [];
        private readonly int _sensors;
        private readonly Dictionary<string, bool> _charted = [];
        private readonly List<string> _log = [];
        private readonly bool[] _dead;
        /// <summary>Assumption: how fast the uncertainty of a held place grows when nothing measures it. A gust carries an aircraft without a position about this far.</summary>
        private const double BlindDriftMps = 1.0;
        /// <summary>Assumption: wheels without a place stand still, and only a slope moves them a little.</summary>
        private const double StandingDriftMps = 0.05;
        private double _blindS, _compute, _comms, _twin, _learning, _lost, _forecastDue, _powerForecast;
        private long _forecasts;
        private Vec3 _forecast;
        private double? _forecastError;
        private bool _hasForecast;
        private double _computeMs;
        private RuntimeAutonomyStepResult? _last;

        public FleetBody(RuntimeAutonomyHost host, DeterministicSimulationClock clock, FleetNodeConfigV1 config, VehicleProfile profile)
        {
            (_host, _clock, _config, _meter, _profile) = (host, clock, config, new(profile), profile);
            _sensors = profile.Sensors.Sensors.Count(s => s.IsEnabled);
            _dead = new bool[host.ActuatorManager.Thrusters.Count];
            var random = new Random(unchecked(config.Seed * 7919 + 101));
            (host.SimulatedSurroundings.HeadingBiasDeg, host.SimulatedSurroundings.HeadingNoiseDeg) = (HeadingBiasStdDeg * Hydronom.Runtime.Sensors.Backends.Sim.SimSurroundings.Gauss(random), HeadingNoiseDeg);
        }

        public FleetVehicleAgent Agent { get; set; } = null!;

        public static FleetVehicleAbility AbilityOf(VehicleProfile p, FleetNodeConfigV1 c)
        {
            var platform = PlatformCapabilityEvaluator.EvaluateStatic(p);
            var limits = p.Safety.OperationalLimits;
            var medium = p.Simulation.Medium;
            bool air = medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air, under = medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Underwater;
            bool Has(string id) => p.Sensors.Sensors.Any(s => s.IsEnabled && string.Equals(s.Kind.ToString(), id, StringComparison.OrdinalIgnoreCase));
            var can = new List<string>();
            if (air && Has("Camera")) can.Add("aerial-survey");
            if (!air && !under && Has("Camera")) can.Add("surface-verification");
            bool ground = medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Ground;
            if (ground) { can.Remove("surface-verification"); if (Has("Camera")) can.Add("ground-verification"); }
            if (under && Has("ImagingSonar")) can.Add("underwater-inspection");
            if (c.Kits > 0) can.Add("cargo");
            if (c.Links.Contains("acoustic") && c.Links.Contains("rf") && !under) can.Add("acoustic-relay");
            can.Add("navigation");
            return new(c.VehicleId, c.DisplayName, c.ProfileId, p.Identity.PlatformKind.ToString(), [air ? "air" : under ? "underwater" : ground ? "ground" : "surface_water"], [.. can],
                p.Physical.CollisionRadiusM, c.HalfHeightM, c.CruiseMps, Math.Max(0.1, limits.MaxVerticalSpeedMps * (air ? 0.6 : 0.8)), limits.MaxDepthM, limits.MaxOperatingTimeSeconds,
                limits.MinBatteryPercent / 100, air, platform.ControlledVerticalMotion.ProfileSupported, c.Links)
            {
                MassKg = p.Physical.Mass.MassKg,
                GearM = Hydronom.Core.Vehicles.Physics.VehiclePlantProfile.Model(p, p.Physical.Mass.MassKg, p.Physical.Mass.InertiaKgM2, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero).Gear is { } gear ? 2 * Math.Max(gear.HalfBaseM, gear.HalfTrackM) : 0
            };
        }

        // ---- What the agent sees: the estimate only ----

        private Hydronom.Runtime.StateRuntime.VehicleStateStore? Store => _host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } s ? s : null;
        public double NowS => _clock.Elapsed.TotalSeconds;
        public DateTime NowUtc => _clock.UtcNow;
        public bool HasEstimate => Store is not null;
        public bool KnowsPlace => HasEstimate && _host.KnowsItsPlace && !PlaceIsOld;
        /// <summary>
        /// Without satellites and without a depth the estimator gives nothing at all, and the last state stays as it was, marked as measured. A vehicle that took it for
        /// its place believed for four minutes that the road was blocked. The control refuses a place of this age too.
        /// </summary>
        private bool PlaceIsOld => _host.DeadReckoningStdM is null && Store?.Current.HorizontalObservedUtc is { } at && (_clock.UtcNow - at).TotalSeconds > PlaceMemoryS;
        private const double PlaceMemoryS = 2;
        public Vec3 Position => Store?.Current.Pose is { } p ? new(p.X, p.Y, p.Z) : Vec3.Zero;
        public Vec3 Velocity => Store?.Current.Twist is { } t ? new(t.Vx, t.Vy, t.Vz) : Vec3.Zero;
        public double YawDeg => Store?.Current.Attitude.YawDeg ?? 0;
        public double PositionStdM => _host.DeadReckoningStdM ?? 0.2 + (_host.SimulatedSurroundings.GnssReportedStdM ?? _host.SimulatedSurroundings.GnssExtraNoiseM) + _blindS * (_profile.Manifest.PlatformKind == VehiclePlatformKind.GroundVehicle ? StandingDriftMps : BlindDriftMps); // The receiver reports its own quality.
        public double? HeightOverGroundM { get; private set; }
        public double InitialWh => _config.BatteryWh;
        public double DrawnWh => _meter.Total.PropulsionWh + _meter.Total.ServoWh + _meter.Total.AvionicsWh + _compute + _comms + _twin + _learning;
        private double _charged, _chargingW;
        private (int Feet, bool Clamped) _deckSwitches;
        public double RemainingWh => Math.Clamp((_config.StartWh ?? _config.BatteryWh) - DrawnWh - _lost + _charged, 0, _config.BatteryWh);
        public double ChargingW => _chargingW;
        public double ChargedWh => _charged;
        public int FeetOnDeck => _deckSwitches.Feet;
        public bool DeckClamped => _deckSwitches.Clamped;
        public double RollDeg => Store?.Current.Attitude.RollDeg ?? 0;
        public double PitchDeg => Store?.Current.Attitude.PitchDeg ?? 0;
        public int CompletedLegs => _host.Tasks.LastReport.CompletedTaskCount;
        public string? LegName => _host.Tasks.CurrentTask?.Name;
        public double? SpeedLimitMps { set => _host.AdvisedSpeedLimitMps = value; }
        public Func<double, double, double>? WaterBelowM { set => _host.WaterBelowM = value; }
        // Three of the four switches at the feet are pressed.
        public bool GearLoaded => _host.StandsOnItsGear;
        public double GroundZ { set => _host.GroundZ = value; }
        public bool CanSteer => _host.DriveHealth?.CanSteer ?? true;
        public bool Repositions => _host.LastConsumedIntent is { DesiredForwardSpeedMps: > 0 };
        public bool HasLeg => !_host.Tasks.IsStandby && _host.Tasks.Snapshot().HasActiveTask;
        public IReadOnlyList<Vec3> RemainingRoute
        {
            get
            {
                var s = _host.Tasks.Snapshot();
                if (!s.HasActiveTask || s.Task is not { } t || t.IsStationKeeping) return [];
                return t.Waypoints.Count > 0 ? [.. t.Waypoints.Skip(Math.Max(0, s.WaypointIndex))] : t.Target is { } p ? [p] : [];
            }
        }

        public void Go(string name, IReadOnlyList<Vec3> route, double toleranceM, double? maxSpeedMps, bool loop)
        {
            var task = TaskDefinition.Route(name, route, loop);
            task.Completion = task.Completion with { AcceptanceRadiusM = toleranceM };
            if (maxSpeedMps is { } v) task.Spatial = task.Spatial with { MaxSpeedMps = v };
            SetTask(task);
        }

        /// <summary>On wheels every height is the height of the road.</summary>
        private void SetTask(TaskDefinition task)
        {
            if (_profile.Manifest.PlatformKind == VehiclePlatformKind.GroundVehicle) task.Spatial = task.Spatial with { HeightsAreGround = true };
            _host.Hover = null;
            _host.Tasks.SetTask(task);
        }

        public void Follow(string name, Vec3 to, Vec3 velocity, double yawDeg)
        {
            if (LegName != name || !HasLeg) SetTask(TaskDefinition.HoldStation(name, to, 7200, 0.3));
            _host.Hover = new(to, velocity, yawDeg);
        }

        public Vec3 DriftMps => _host.DriftWorldMps;

        public void Back(string name, IReadOnlyList<Vec3> route, double speedMps)
        {
            var task = TaskDefinition.Route(name, route, false);
            task.Completion = task.Completion with { AcceptanceRadiusM = 1.2 };
            task.Spatial = task.Spatial with { MinSpeedMps = speedMps, MaxSpeedMps = speedMps, Backwards = true };
            SetTask(task);
        }

        public void Escape(Vec3 to, double speedMps)
        {
            var task = TaskDefinition.Route("FleetEvade", [to], false);
            task.Completion = task.Completion with { AcceptanceRadiusM = 1.5 };
            task.Spatial = task.Spatial with { MinSpeedMps = speedMps };
            SetTask(task);
        }

        public void Vertical(string name, double z)
        {
            var p = Position;
            _host.Hover = null;
            _host.Tasks.SetTask(new TaskDefinition(name, new Vec3(p.X, p.Y, z)) { Kind = TaskKind.DiveToDepth, Completion = TaskCompletionCriteria.ForKind(TaskKind.DiveToDepth) with { AcceptanceRadiusM = z == 0 ? 0.15 : 0.5 } });
        }

        // A task that only asks for a height is over when it is reached, and then the vehicle keeps the place where it happens to be. Here the place counts all the way.
        public void Descend(string name, Vec3 to) => SetTask(TaskDefinition.HoldStation(name, to, 7200, 0.5));

        public void Hold(string name, Vec3 at) => SetTask(TaskDefinition.HoldStation(name, at, 7200, 2.0));
        public void Clear() { _host.Hover = null; _host.Tasks.ClearTask(); }

        public void SetObstacle(string id, string kind, double x, double y, double radiusM, bool active)
        {
            if (_charted.TryGetValue(id, out bool was) ? was == active : !active) return;
            _charted[id] = active;
            _host.WorldModel.Upsert(new HydronomWorldObject
            {
                Id = id, Kind = "obstacle", Name = kind, Layer = "mission", X = x, Y = y, Z = 0, Radius = radiusM, Width = radiusM * 2, Height = radiusM * 2, IsActive = active, IsBlocking = active
            });
        }

        private readonly Dictionary<string, Vec3> _seenAt = [];

        public void FreeObstacle(string id)
        {
            if (_seenAt.Remove(id, out var at)) _host.WorldModel.ConfirmSensorClearedRegion(at, 0.05, ObstacleObservationSource.ExternalTrack, NowUtc);
        }

        public void SeeObstacle(string id, Vec3 position, double radiusM, double uncertaintyM, Vec3 velocity, double lifeS, bool own) =>
            _host.WorldModel.UpsertDynamicSensorObstacle(new DynamicObstacleEntry(id, _seenAt[id] = position with { Z = Position.Z }, radiusM, uncertaintyM,
                ObstacleObservationSource.ExternalTrack, NowUtc, NowUtc.AddSeconds(lifeS), own ? 0.9 : 0.8, velocity));

        public PositionFixResult Fix(ExternalPositionFix fix) => _host.ApplyExternalPositionFix(fix);

        // ---- One step ----

        public async Task<FleetNodeReportV1> StepAsync(FleetNodeStepV1 step)
        {
            long began = Stopwatch.GetTimestamp();
            _blindS = !HasEstimate || KnowsPlace ? 0 : _blindS + 0.05;
            _host.DynamicCurrentEastOverride = step.FlowEast;
            _host.DynamicCurrentNorthOverride = step.FlowNorth;
            _host.ExternalForceWorldN = new(step.Force.X, step.Force.Y, step.Force.Z);
            _host.SimulatedSeabedZ = step.GroundZ;
            if (step.Ground is not null || step.Surface is not null || step.Deck is not null || step.DeckLoad is not null || _host.SharedSurroundings is not null) Surround(step);
            _host.SimulatedSurroundings.GnssBlocked = step.GnssBlocked;
            _host.SimulatedSurroundings.GnssExtraNoiseM = Math.Max(GnssNoiseM, step.GnssNoiseM);
            var thrusters = _host.ActuatorManager.Thrusters;
            for (int i = 0; i < _dead.Length; i++)
            {
                bool dead = step.DeadThrusters?.Contains(thrusters[i].Channel) == true;
                if (dead == _dead[i]) continue;
                _dead[i] = dead;
                _host.ActuatorManager.SetThrusterHealth(thrusters[i].Channel, !dead);
                _log.Add($"thruster {thrusters[i].Id} {(dead ? "failed" : "works again")}");
            }
            for (int i = 0; i < thrusters.Count; i++)
            {
                var faults = step.DriveFaults?.Where(f => f.Channel == thrusters[i].Channel).ToArray() ?? [];
                if (faults.Length == 0) { _host.SimulatedDrives.Clear(i); continue; }
                var stuck = Array.Find(faults, f => f.Kind == "Stuck");
                _host.SimulatedDrives.Set(i, faults.Where(f => f.Kind == "Weak").Select(f => f.Value ?? 0).DefaultIfEmpty(1).Min(), stuck is not null, stuck?.Value,
                    faults.Where(f => f.Kind == "Slow").Select(f => f.Value ?? 0).DefaultIfEmpty(0).Max());
            }
            _lost += step.EnergyLossWh;
            _charged += step.ChargeWh;
            _chargingW = step.ChargeWh / 0.05 * 3600;
            _deckSwitches = (step.DeckFeet, step.DeckClamped);
            _host.CurrentBatteryWhOverride = RemainingWh;
            if (step.Tick == 1 || step.Tick % 20 == 0)
            {
                var health = _host.TelemetryPipeline?.SensorRuntime.GetHealth().Sensors;
                Agent.UpdateSensors(_profile.Sensors.Sensors.Select(s => (s.Kind.ToString(), s.IsEnabled)),
                    health is null ? [] : health.Select(s => (s.DataKind.ToString(), s.State.ToString())));
            }
            Agent.Update(step);
            var execution = Agent.Execution;
            var r = _last = await _host.StepOnceAsync();
            if (r.ExternalApplied) throw new InvalidOperationException("External input in isolated SIL");
            if (r.ExternalHydRustResult is { Succeeded: false } bad) throw new InvalidOperationException($"HydRust failed: {bad.DiagnosticReason}");
            _meter.Add(r, 0);
            double hours = r.DtSeconds / 3600;
            _compute += ComputeW * hours;
            if (_config.TwinMode is "Shadow" or "PredictiveAdvisory") _twin += TwinW * hours;
            if (_config.LearningMode is "Passive" or "Active") _learning += LearningW * hours;
            if (_config.LearningMode is "Passive" or "Active") Observe(r);
            HeightOverGroundM = _host.TelemetryPipeline?.LastSamples.Select(s => s.Data).OfType<Hydronom.Core.Sensors.Dvl.Models.DvlSampleData>().LastOrDefault() is { BottomLock: true } d ? d.AltitudeM : HeightOverGroundM;
            Forecast();
            var (outbox, log) = Agent.Drain();
            foreach (var m in outbox) _comms += m.Bytes * (m.Link == "acoustic" ? AcousticJoulesPerByte : RfJoulesPerByte) / 3600;
            _computeMs += Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            var (p, v, o) = (r.State.Position, r.State.LinearVelocity, r.State.Orientation);
            if (_log.Count > 0) { log = [.. _log, .. log]; _log.Clear(); }
            bool detail = step.Tick % _config.DetailEvery == 0;
            var report = new FleetNodeReportV1(step.Tick, V(p), V(v), o.RollDeg, o.PitchDeg, o.YawDeg)
            {
                Execution = execution, Assistance = Agent.DrainAid(),
                FeetOnDeck = _host.LastPlantStep?.FeetOnDeck ?? 0,
                OnDeck = _host.LastPlantStep is { FeetOnDeck: > 0 } q ? new(V(q.ForceOnDeckWorldN), V(q.TorqueOnDeckWorldNm)) : null,
                Docking = Agent.DockingState,
                Orders = Agent.EquipmentOrders,
                WheelSlip = _host.LastPlantStep?.SlipRatio is { Length: > 0 } slip ? Math.Round(slip.Average(Math.Abs), 3) : null,
                Outbox = outbox.Length > 0 ? outbox : null, Log = log.Length > 0 ? log : null, Detail = detail ? Describe(r) : null
            };
            if (detail) _computeMs = 0;
            return report;
        }

        /// <summary>Puts what the shared world has around the vehicle into its simulated body. No decision reads it: an estimate only comes from the sensors.</summary>
        private void Surround(FleetNodeStepV1 step)
        {
            var at = _last?.State.Position ?? new Vec3(_config.Start.X, _config.Start.Y, _config.Start.Z);
            static Vec3 W(Vector3SiV1 v) => new(v.X, v.Y, v.Z);
            var ground = step.Ground is { } g ? new GroundPlane(at.X, at.Y, step.GroundZ, g.SlopeEast, g.SlopeNorth, g.Friction, g.Rolling) : new GroundPlane(at.X, at.Y, step.GroundZ, Friction: 0.5);
            _host.SharedSurroundings = new PlantSurroundings
            {
                FlowWorldMps = new(step.FlowEast, step.FlowNorth, 0), Ground = ground,
                SurfaceZ = step.Surface?.Z ?? 0, SurfaceSlopeX = step.Surface?.SlopeEast ?? 0, SurfaceSlopeY = step.Surface?.SlopeNorth ?? 0, SurfaceRateMps = step.Surface?.RateMps ?? 0,
                Deck = step.Deck is { } d ? new MovingDeck(W(d.Center), new Orientation(d.RollDeg, d.PitchDeg, d.YawDeg), W(d.Velocity), W(d.AngularVelocityRad), d.HalfLengthM, d.HalfWidthM, d.Friction, d.ClampHoldN) : null,
                ExternalForceWorldN = step.DeckLoad is { } l ? W(l.ForceWorldN) : Vec3.Zero, ExternalTorqueBodyNm = step.DeckLoad is { } t ? W(t.TorqueBodyNm) : Vec3.Zero
            };
        }

        /// <summary>
        /// Compares where the vehicle expected itself five seconds ahead with where its estimate is then. The error is measured in every twin mode that computes.
        /// </summary>
        private void Forecast()
        {
            if (_config.TwinMode is not ("Shadow" or "PredictiveAdvisory") || !HasEstimate) return;
            if (_hasForecast && NowS >= _forecastDue)
            {
                _forecastError = (Position - _forecast).Length;
                _hasForecast = false;
                _forecasts++;
            }
            if (_hasForecast) return;
            var state = _host.LastSilProposal is { ObservationUtc: { } made } proposal && (NowUtc - made).TotalSeconds < 0.5
                ? proposal.Considered.FirstOrDefault(x => proposal.CanEmitLiveCommand ? x.CandidateId == proposal.SelectedCandidateId : x.IsReferencePlan) : null;
            if (state is { HorizonSeconds: { } horizon } && state.FinalState.IsFinite && horizon > 0.2)
                (_forecast, _forecastDue, _hasForecast, _horizon) = (state.FinalState.PositionWorldM, NowS + horizon, true, horizon);
            _powerForecast = Agent.Energy.MeasuredMovingW;
        }

        private double _horizon;

        /// <summary>Thrust of this step. HydRust gets no order while nothing drives the vehicle, and its last answer is then not what the motors do.</summary>
        private static double[] ThrustsOf(RuntimeAutonomyStepResult r) =>
            r.ExternalHydRustResult is not { Succeeded: true } rust ? [] : r.ForceBody.Length + r.TorqueBody.Length > 1e-9 ? rust.ThrustsNewtons : new double[rust.ThrustsNewtons.Length];

        /// <summary>One sample for the identification: the own estimate and the thrust that HydRust reports. Nothing of the simulated truth goes in.</summary>
        private void Observe(RuntimeAutonomyStepResult r)
        {
            if (Store?.Current is not { } s || r.ExternalHydRustResult is not { Succeeded: true }) return;
            double[] thrusts = ThrustsOf(r);
            var thrusters = _host.ActuatorManager.Thrusters;
            var (force, torque) = (Vec3.Zero, Vec3.Zero);
            for (int i = 0; i < thrusters.Count && i < thrusts.Length; i++)
            {
                var (f, at) = (thrusters[i].ForceDir * thrusts[i], thrusters[i].Position);
                force += f;
                torque += new Vec3(at.Y * f.Z - at.Z * f.Y, at.Z * f.X - at.X * f.Z, at.X * f.Y - at.Y * f.X);
            }
            _samples.Add(new(NowS, r.DtSeconds, s.Pose.X, s.Pose.Y, s.Pose.Z, s.Twist.Vx, s.Twist.Vy, s.Twist.Vz, s.Attitude.YawDeg, s.Twist.YawRateDegSec, force.X, force.Y, force.Z, torque.Z, 0,
                AppliedTorqueBodyX: torque.X, AppliedTorqueBodyY: torque.Y, EstRollDeg: s.Attitude.RollDeg, EstPitchDeg: s.Attitude.PitchDeg));
        }

        /// <summary>
        /// After the mission: identifies the dynamics from the first 70 % of the motion and tests the result on the rest, in windows of ten seconds. The model is
        /// accepted only when it predicts the unseen part better than the profile does. It never changes the run it was learned in.
        /// </summary>
        public string? Learn()
        {
            if (_config.LearningMode is not ("Passive" or "Active")) return null;
            long began = Stopwatch.GetTimestamp();
            bool air = Agent.Ability.PoweredLift, planar = !air && !Agent.Ability.ControlsHeight;
            var nominal = DynamicsModelParameters.FromNominalProfile(_profile);
            var identifier = new DynamicsSystemIdentifier();
            const int window = 200;
            // Seven tenths of the samples in which the vehicle moves are for learning. A vehicle that ends its work early still keeps motion for the test.
            static bool Moves(SystemIdObservationSample q) => Math.Abs(q.EstVxWorld) + Math.Abs(q.EstVyWorld) >= 0.2;
            int moving = (int)(_samples.Count(Moves) * 0.7), split = _samples.FindIndex(q => Moves(q) && --moving <= 0);
            if (split < 0) split = _samples.Count;
            string? problem = _samples.Count < 4 * window ? "TOO_FEW_SAMPLES" : null;
            var learned = nominal;
            double Error(DynamicsModelParameters model)
            {
                double sum = 0;
                int n = 0;
                for (int i = split; i + window <= _samples.Count; i += window)
                {
                    var part = _samples.GetRange(i, window);
                    // A window in which the vehicle rests says nothing about its dynamics.
                    if (part.Average(q => Math.Abs(q.EstVxWorld) + Math.Abs(q.EstVyWorld)) < 0.2 || part[^1].SimTimeSec - part[0].SimTimeSec > 11) continue;
                    var m = identifier.EvaluateHeldOutPrediction(model, part, planar, enableAerialGravity: air);
                    if (!double.IsFinite(m.PositionRmseM)) continue;
                    sum += m.PositionRmseM * m.PositionRmseM;
                    n++;
                }
                return n < 5 ? double.NaN : Math.Sqrt(sum / n);
            }
            double before = double.NaN, after = double.NaN;
            if (problem is null)
                try
                {
                    learned = identifier.IdentifyFromObservations(nominal, _samples.GetRange(0, split), "Learned", allowHeaveIdentification: !planar, isPlanarMedium: planar, enableAerialGravity: air);
                    (before, after) = (Error(nominal), Error(learned));
                    problem = learned.FallbackToNominalTriggered ? learned.FallbackReason ?? "FALLBACK" : !double.IsFinite(after) ? "NO_HELD_OUT_MOTION" : after >= before ? "NOT_BETTER_THAN_PROFILE" : null;
                }
                catch (ArgumentException e) { problem = e.Message; }
            static double? F(double v) => double.IsFinite(v) ? Math.Round(v, 5) : null;
            static object T(Vec3 v) => new { X = F(v.X), Y = F(v.Y), Z = F(v.Z) };
            return JsonSerializer.Serialize(new
            {
                Contract = "blue-horizon-learning/1", _config.RunId, _config.VehicleId, _config.ProfileId, _config.ScenarioId, _config.Seed, _config.LearningMode, UsedModel = _host.ActiveTwinDynamicsModel?.ModelVersion ?? "nominal_v1",
                Samples = _samples.Count, TrainSamples = split, Accepted = problem is null, Reason = problem ?? "BETTER_ON_UNSEEN_DATA", HeldOutPositionRmseNominalM = F(before), HeldOutPositionRmseLearnedM = F(after),
                IdentificationMs = Math.Round(Stopwatch.GetElapsedTime(began).TotalMilliseconds, 1), LearningCostWh = F(_learning), learned.IdentificationResidualRms, learned.PosteriorUncertaintyIndex, learned.SurgeExcitationSamples, learned.YawExcitationSamples, learned.HeaveExcitationSamples,
                MeasuredMovingW = F(Agent.Energy.MeasuredMovingW), MeasuredSpeedMps = F(Agent.Energy.MeasuredSpeedMps), Agent.Energy.NominalMovingW, Agent.Energy.NominalSpeedMps,
                Model = new { MassKg = F(learned.MassKg), Inertia = T(learned.Inertia), LinearDrag = T(learned.LinearDragBody), QuadraticDrag = T(learned.QuadraticDragBody), AngularLinearDrag = T(learned.AngularLinearDragBody), AngularQuadraticDrag = T(learned.AngularQuadraticDragBody) },
                Nominal = new { MassKg = F(nominal.MassKg), LinearDrag = T(nominal.LinearDragBody), QuadraticDrag = T(nominal.QuadraticDragBody), AngularLinearDrag = T(nominal.AngularLinearDragBody) }
            }, new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
        }

        private static Vector3SiV1 V(Vec3 v) => new(Math.Round(v.X, 3), Math.Round(v.Y, 3), Math.Round(v.Z, 3));

        private FleetNodeDetailV1 Describe(RuntimeAutonomyStepResult r)
        {
            static double R(double v, int d = 2) => double.IsFinite(v) ? Math.Round(v, d) : 0;
            var e = _meter.Total;
            var back = Agent.SafeReturn();
            double use = Math.Max(5, Agent.PowerW), usable = Math.Max(0, RemainingWh - Agent.ReserveWh - back.EnergyWh);
            var intent = _host.LastConsumedIntent;
            double[] thrust = ThrustsOf(r);
            var health = _host.TelemetryPipeline?.SensorRuntime.GetHealth().Sensors;
            string source = _host.DeadReckoningStdM is not null ? Position.Z < FleetVehicleAgent.SurfaceAntennaZ - 0.05 ? "DVL+IMU" : "GNSS+DVL" : _host.SimulatedSurroundings.GnssBlocked ? "NONE" : "GNSS";
            using var me = _describes++ % 100 == 0 ? Process.GetCurrentProcess() : null;
            if (me is not null) _workingSet = me.WorkingSet64 / 1048576.0;
            return new(R(NowS, 3), r.ControlMode, Agent.Activity, Agent.TaskId, Agent.TaskRevision, R(Agent.Progress), r.ControlMode == "OBSERVABILITY_BLOCKED" ? Short(_host.LastObservabilityDecision?.Summary) : Short(intent?.Reason), HasEstimate ? V(Position) : null, HasEstimate ? R(YawDeg, 1) : null,
                R(PositionStdM), source, R(intent?.DesiredForwardSpeedMps ?? 0), intent is null ? null : V(intent.TargetPosition),
                new(_config.BatteryWh, R(RemainingWh, 3), R(e.PropulsionWh, 3), R(e.AvionicsWh, 3), R(_compute, 3), R(_comms, 4), R(_twin, 3), R(_learning, 3), R(_lost, 3), R(back.EnergyWh), R(Agent.ReserveWh), R(usable * 3600 / use, 0)) { ChargedWh = R(_charged, 3), ServoWh = R(e.ServoWh, 3) },
                [.. thrust.Select(t => R(t))], [.. _host.ActuatorManager.Thrusters.Select(t => t.IsHealthy)], Array.Exists(thrust, t => t != 0) ? R(r.AllocationReport.SaturationRatio, 3) : 0,
                new(_config.TwinMode, _hasForecast ? V(_forecast) : null, R(_horizon), null, R(_powerForecast, 1), R(Agent.Energy.MeasuredSpeedMps), R(Agent.Energy.NominalMovingW, 1), R(Agent.Energy.NominalSpeedMps),
                    _forecastError is { } err ? R(err, 3) : null, _forecasts, Agent.TwinActs) { RiskWith = Agent.Foreseen?.Id, RiskInS = Agent.Foreseen?.InS, RiskDistanceM = Agent.Foreseen?.DistanceM, AdvisedPace = Agent.Foreseen?.Pace, Interventions = Agent.PaceChanges }, R(_computeMs, 3))
            {
                Route = [.. RemainingRoute.Take(12).Select(V)], Way = Agent.OwnTrack is { } t0 ? [.. t0.Way.Select(q => new Vector3SiV1(q.X, q.Y, q.Z))] : null,
                Drives = _host.DriveHealth is { } drives ? new([.. drives.Shares.Select(x => R(x))], [.. drives.StuckN.Select(x => R(x, 1))], drives.CanSteer, drives.ClearanceM is { } gap ? R(gap) : null) : null,
                Trace = Trace(r),
                SensorHealth = health is null ? null : [.. health.Select(s => $"{s.DataKind}:{s.State}")],
                Peers = [.. Agent.Peers.Select(q => q.Id)], PeersHeardS = [.. Agent.Peers.Select(q => R(q.HeardS, 1))], GroundHeardS = R(Agent.GroundHeardS, 1),
                LocalObservations = Agent.Knowledge.LocalCount, SharedObservations = Agent.Knowledge.SharedCount, RejectedObservations = Agent.Knowledge.DuplicateCount + Agent.Knowledge.ExpiredCount + Agent.Knowledge.RejectedCount,
                DecisionTruthReads = _host.LastDecisionStateProvenance?.DecisionTruthReadCount ?? 0, PhysicalOutputs = _host.PhysicalOutputCount, CSharpAllocations = _host.CSharpAllocatorCallCount,
                HydRustCommands = _host.ExternalHydRustCommandCount, HydRustFailed = _host.ExternalHydRustFailedCount, HydRustPid = _host.ExternalHydRustHostPid, RuntimePid = Environment.ProcessId, PowerW = R(Agent.PowerW, 1),
                Relief = NowS - _reliefTold >= (Agent.Docks ? 1 : 5) && Agent.DescribeRelief() is { } relief && (_reliefTold = NowS) >= 0 ? relief : null,
                GcCollections = GC.CollectionCount(0), WorkingSetMb = R(_workingSet, 1)
            };
        }

        private int _describes;
        private double _reliefTold = -5;
        private double _workingSet;
        private static string Short(string? reason) => reason is null ? "NONE" : reason.IndexOf('|') is > 0 and var cut ? reason[..cut] : reason.Length > 90 ? reason[..90] : reason;
    }
}

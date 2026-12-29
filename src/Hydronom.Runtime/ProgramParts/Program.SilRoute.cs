using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.State;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private static async Task<int> RunSilRouteAsync()
    {
        var pipe = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            var line = await Console.In.ReadLineAsync();
            if (line == null || line.Length > 65536) throw new InvalidDataException("Missing or oversized route");
            string root = AppContext.BaseDirectory;
            string shipped = Path.Combine(root, "Vehicles", "Profiles");
            using var request = JsonDocument.Parse(line);
            if (request.RootElement.TryGetProperty("Query", out _))
            {
                await pipe.WriteLineAsync(JsonSerializer.Serialize(DescribeProfile(JsonSerializer.Deserialize<SilProfileQueryV2>(line)!, shipped)));
                await pipe.FlushAsync();
                return 0;
            }
            var route = ReadMission(request.RootElement, line);
            string profiles = route.ProfilesRoot is { } own ? Path.GetFullPath(own) : shipped;
            var profile = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: route.ProfilesRoot is null)
                .Single(p => p.Identity.ProfileId == route.ProfileId);
            var settings = new Dictionary<string, string?>
            {
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = profiles,
                ["VehicleProfile:ProfileId"] = route.ProfileId,
                ["VehicleProfile:VehicleId"] = profile.Identity.VehicleId,
                ["VehicleProfile:SensorSource"] = "Profile",
                ["Simulation:Mode"] = "Sim",
                ["Simulation:AllowExternalPoseOverride"] = "false",
                ["SensorSource:Type"] = "None",
                ["ScenarioRuntime:Enabled"] = "false",
                ["MotorController:Type"] = "Mock",
                ["Runtime:TickMs"] = "50",
                ["Runtime:DecisionStateMode"] = "EstimatedOnly",
                ["Runtime:EnforceMissionObservability"] = "true",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:TelemetrySummary:RandomSeed"] = (route.Seed ?? 1337).ToString(CultureInfo.InvariantCulture),
                ["Runtime:TelemetrySummary:VehicleId"] = profile.Identity.VehicleId,
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["ActiveDigitalTwin:Mode"] = route.TwinMode ?? "Shadow"
            };
            if (route.Environment is { } env)
            {
                settings["Simulation:CurrentEastMps"] = env.CurrentEastMps.ToString("R", CultureInfo.InvariantCulture);
                settings["Simulation:CurrentNorthMps"] = env.CurrentNorthMps.ToString("R", CultureInfo.InvariantCulture);
                settings["Simulation:WindNorthMps"] = env.WindNorthMps.ToString("R", CultureInfo.InvariantCulture);
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var clock = new DeterministicSimulationClock(DeterministicSimulationClock.DefaultEpochUtc, TimeSpan.FromMilliseconds(50));
            await using var host = new RuntimeAutonomyHost(config, clock, root, startNetworkServers: false);
            await host.InitializeAsync();
            if (host.ActiveVehicleContext.ProfileId != route.ProfileId || !host.CommandServer.TryArmDirect())
                throw new InvalidOperationException("SIL initialization rejected");
            foreach (var o in route.Obstacles ?? [])
                host.WorldModel.Upsert(new HydronomWorldObject
                {
                    Id = o.Id, Kind = o.Kind, Name = o.Id, Layer = "mission", X = o.X, Y = o.Y, Z = 0,
                    Radius = o.RadiusM, Width = o.RadiusM * 2, Height = o.RadiusM * 2, IsActive = true, IsBlocking = true
                });
            var legs = new SilLegSequence(host, route.Legs);
            legs.Start();
            var energy = new SilEnergyMeter(profile);
            long sequence = 0;
            while (await Console.In.ReadLineAsync() is { } command && command != "stop")
            {
                if (command != "step") throw new InvalidDataException("Only step and stop are supported");
                long started = Stopwatch.GetTimestamp();
                var result = await host.StepOnceAsync();
                double computeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var progress = legs.Advance();
                energy.Add(result, host.LastSailRudderDeflectionDeg);
                if (result.ExternalApplied || result.ExternalHydRustResult != null)
                    throw new InvalidOperationException("External input/output in isolated SIL");
                var pos = result.State.Position;
                var o = result.State.Orientation;
                await pipe.WriteLineAsync(JsonSerializer.Serialize(new SilObservationV1(1, result.ActiveProfileId,
                    result.VehicleId, ++sequence, clock.Elapsed.TotalSeconds, new(pos.X,pos.Y,pos.Z),
                    o.RollDeg, o.PitchDeg, o.YawDeg, result.ControlMode, DescribeStep(host, result, computeMs, progress, energy))));
                await pipe.FlushAsync();
            }
            return 0;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync(e.Message);
            return 1;
        }
    }

    private static SilDetailV1 DescribeStep(RuntimeAutonomyHost host, RuntimeAutonomyStepResult result, double computeMs,
        SilTaskProgressV1 progress, SilEnergyMeter energy)
    {
        static Vector3SiV1 V(Vec3 v) => new(v.X, v.Y, v.Z);
        SilEstimateV1? estimate = null;
        if (host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } store)
        {
            var c = store.Current;
            estimate = new(new(c.Pose.X, c.Pose.Y, c.Pose.Z), c.Attitude.RollDeg, c.Attitude.PitchDeg, c.Attitude.YawDeg,
                new(c.Twist.Vx, c.Twist.Vy, c.Twist.Vz));
        }
        SilTwinStateV1? twin = result.LastTwinSnapshot is { } t
            ? new(t.Mode.ToString(), t.SimulationTimeSeconds, new(t.PosX, t.PosY, t.PosZ), t.YawDeg,
                t.PositionUncertaintyStdM, t.VelocityUncertaintyStdMps, t.IsFresh, t.ModelHashSha256)
            : null;
        var intent = host.LastConsumedIntent;
        return new SilDetailV1(V(result.State.LinearVelocity), V(result.State.AngularVelocity), V(result.ForceBody), V(result.TorqueBody),
            estimate, progress,
            DescribeThrusters(host, result) ?? [],
            twin, intent?.Kind.ToString() ?? "None", intent?.Reason ?? "NONE", result.AllocationReport.SaturationRatio, computeMs,
            result.LastObservabilityDecision is { } g
                ? new(g.ObjectiveKind.ToString(), g.IsAuthorized, g.AggregateConfidence, g.AxisChecks.Select(a => new SilAxisEvidenceV1(a.AxisName,
                    a.Required, a.ProfileCapable, a.ObservationValid, a.Mode.ToString(), a.ObservationAgeMs is { } age && double.IsFinite(age) ? age : null, a.Reason) { Controllable = a.Controllable }).ToArray(), g.Summary)
                : null,
            energy.HasSail ? new(host.LastSailRudderDeflectionDeg, host.LastWindNorthMps)
            {
                Maneuver = host.LastSailGuidance?.Maneuver.ToString(), HeadingDeg = host.LastSailGuidance?.HeadingDeg, WindAngleDeg = host.LastSailGuidance?.WindAngleDeg,
                LeewayDeg = host.LastSailGuidance?.LeewayDeg
            } : null, energy.Total)
        {
            Commanded = Wrench(result.LimitReport.Input), Requested = Wrench(result.AllocationReport.RequestedForceBody, result.AllocationReport.RequestedTorqueBody),
            Limits = LimitNames(result.LimitReport.Flags), Allocation = DescribeAllocation(result.AllocationReport),
            Sensors = DescribeSensors(host), Fusion = DescribeFusion(host),
            Intent = intent is null ? null : new(V(intent.TargetPosition), Real(intent.TargetHeadingDeg), Real(intent.DesiredForwardSpeedMps), Real(intent.DesiredDepthMeters),
                Real(intent.DesiredAltitudeMeters), intent.HoldHeading, intent.HoldDepth, intent.AllowReverse, Real(intent.RiskLevel)),
            Chain = DescribeChain(result),
            Proposal = DescribeProposal(host.LastSilProposal), ProposalSkipped = host.SilProposalSkipped, Forecasts = DescribeForecasts(host),
            Plan = DescribePlan(host), Clearance = host.LastClearance,
            Arrival = host.Tasks.LastArrivalCheck is { } a && double.IsFinite(a.ErrorM)
                ? new(a.Kind.ToString(), a.ErrorM, a.ToleranceM, Finite(a.VerticalErrorM), a.VerticalToleranceM, Finite(a.HeadingErrorDeg), a.SpeedMps, a.SpeedLimitMps, a.Satisfied) : null,
            Unreported = DescribeThrusters(host, result) is null ? ["Thrusters"] : null
        };
    }

    // ---- Read-outs of what the host already computed. None of them reads a sensor or advances anything. ----

    private static double Real(double v) => double.IsFinite(v) ? v : 0;
    private static SilWrenchV1 Wrench(Vec3 f, Vec3 t) => new(f.X, f.Y, f.Z, t.X, t.Y, t.Z);
    private static SilWrenchV1 Wrench(DecisionCommand c) => new(c.Fx, c.Fy, c.Fz, c.Tx, c.Ty, c.Tz);

    private static readonly System.Reflection.FieldInfo[] LimitFields = typeof(LimitFlags).GetFields().Where(f => f.FieldType == typeof(bool)).ToArray();
    private static string[] LimitNames(LimitFlags flags)
    {
        if (!flags.Any) return [];
        object boxed = flags;
        return LimitFields.Where(f => (bool)f.GetValue(boxed)!).Select(f => f.Name).ToArray();
    }

    private static SilAllocationV1 DescribeAllocation(ActuatorAllocationReport a) => new(a.Success, a.Reason, Wrench(a.AchievedForceBody, a.AchievedTorqueBody),
        Wrench(a.ForceErrorBody, a.TorqueErrorBody), Real(a.NormalizedError), a.ActiveThrusterCount, a.HealthyThrusterCount, a.HadSaturation, a.AuthorityLimited, a.ReverseClampCount);

    /// <summary>
    /// Output of each thruster. With a separate hydrust-host it is what that process acknowledged, never what C# would have allocated.
    /// Null when it was not asked in this tick, because the Runtime neutralized the output itself, and when its answer does not fit the thrusters.
    /// </summary>
    private static SilThrusterV1[]? DescribeThrusters(RuntimeAutonomyHost host, RuntimeAutonomyStepResult result)
    {
        var thrusters = host.ActuatorManager.Thrusters;
        if (thrusters.Count == 0) return [];
        if (result.ExternalHydRustResult is not { } rust)
            return host.ExternalHydRustHostPid is null ? [.. thrusters.Select(x => new SilThrusterV1(x.Id, x.Current, x.ComputeThrustN(x.Current), x.IsHealthy))] : null;
        return !rust.Succeeded || result.AllocationReport.Reason != rust.DiagnosticReason || rust.ThrustsNewtons.Length != thrusters.Count ? null
            : [.. thrusters.Select((x, i) => new SilThrusterV1(x.Id, x.ThrustToNormalized(rust.ThrustsNewtons[i]), rust.ThrustsNewtons[i], x.IsHealthy))];
    }

    private static SilPlanV1 DescribePlan(RuntimeAutonomyHost host)
    {
        var (plan, route) = (host.PlanningSnapshot, host.PlanningSnapshot.GlobalPath.Route);
        string status = plan.Error ?? route?.Status.ToString() ?? plan.Summary.Split(' ')[0];
        double z = plan.Context.Goal.TargetPosition.Z;
        return new(plan.IsValid, status, route?.Revision ?? 0, [.. (route?.Points ?? []).Select(p => new Vector3SiV1(p.X, p.Y, z))], Finite(route?.ClearanceM), Finite(route?.MarginM),
            route?.BlockedBy, Real(plan.Trajectory.Risk.RiskScore), plan.RequiresSlowMode, Finite(plan.AgeMs), plan.TaskRevision, plan.WorldRevision);
    }

    /// <summary>State of the sensors and what they delivered in this tick.</summary>
    private static SilSensorV1[]? DescribeSensors(RuntimeAutonomyHost host)
    {
        if (host.TelemetryPipeline is not { } pipeline) return null;
        var used = pipeline.FusionHost.LastFusionDiagnostics.UsedSensorIds;
        return pipeline.SensorRuntime.GetHealth().Sensors.Select(s => new SilSensorV1(s.SensorId, s.DataKind.ToString(), s.State.ToString(),
            s.LastGoodSampleUtc == default ? null : (s.LastGoodSampleUtc - DeterministicSimulationClock.DefaultEpochUtc).TotalSeconds,
            Real(s.TargetRateHz), s.ErrorCount, string.IsNullOrWhiteSpace(s.LastError) ? null : s.LastError, used.Contains(s.SensorId))
            { Measurement = DescribeSample(pipeline.LastSamples.LastOrDefault(q => q.Sensor.SensorId == s.SensorId)) }).ToArray();
    }

    /// <summary>The values as the sensor delivered them. A beam without a return is null.</summary>
    private static SilMeasurementV1? DescribeSample(Hydronom.Core.Sensors.Common.Models.SensorSample sample)
    {
        double at = (sample.TimestampUtc - DeterministicSimulationClock.DefaultEpochUtc).TotalSeconds;
        const double degrees = 180 / Math.PI;
        return sample.Data switch
        {
            Hydronom.Core.Sensors.Gps.Models.GpsSampleData { X: { } x, Y: { } y } g => new(at, "map") { PositionM = new(x, y, g.Z ?? 0) },
            Hydronom.Core.Sensors.Imu.Models.ImuSampleData i => new(at, "base_link")
            {
                AccelerationMps2 = new(i.Ax, i.Ay, i.Az), AngularVelocityDegSec = new(i.GxRadSec * degrees, i.GyRadSec * degrees, i.GzRadSec * degrees),
                AttitudeDeg = i is { RollDeg: { } r, PitchDeg: { } p, YawDeg: { } w } ? new(r, p, w) : null
            },
            Hydronom.Core.Sensors.Depth.Models.DepthSampleData { Valid: true } d => new(at, "map") { DepthM = d.DepthMeters, PressureKPa = d.PressureKPa, AltitudeM = d.AltitudeMeters },
            Hydronom.Core.Sensors.Lidar.Models.LaserScan { Points.Count: > 1 } l => new(at, "base_link")
            {
                Scan = new(l.AngleMinDeg, l.AngleIncrementDeg, l.RangeMinMeters, l.RangeMaxMeters, l.Points.Select(q => q.Hit ? Math.Round(q.RangeMeters, 3) : (double?)null).ToArray())
            },
            _ => null
        };
    }

    private static SilFusionV1? DescribeFusion(RuntimeAutonomyHost host) => host.TelemetryPipeline?.FusionHost.LastFusionDiagnostics is { } f
        ? new(f.FusionEngineName, f.InputSampleCount, f.UsedSampleCount, f.RejectedSampleCount, Real(f.Confidence)) : null;

    private static SilDecisionChainV1? DescribeChain(RuntimeAutonomyStepResult result)
    {
        var (chain, state) = (result.LastDecisionChainValidation, result.LastDecisionStateProvenance);
        if (chain is null && state is null) return null;
        var seen = chain?.ObservedRevisions ?? default;
        return new(chain?.IsAuthorized, chain?.ReasonCode ?? "NOT_EVALUATED", chain?.MismatchedRevisions.ToArray() ?? [], seen.AuthorityEpoch, seen.TaskRevision,
            seen.PlanRevision, seen.WorldRevision, seen.EstimateRevision, state?.SourceKind, state?.ReasonCode, state?.DecisionTruthReadCount)
        {
            StateSeconds = SimSeconds(state?.StateTimestampUtc), StateAgeMs = Finite(state?.StateAgeMs), StateAgeLimitMs = state?.MaxStateAgeMs,
            StateRejection = state?.Rejection, Observations = DescribeObservations(state)
        };
    }

    private static double? SimSeconds(DateTime? at) => at is { } t && t != default ? (t - DeterministicSimulationClock.DefaultEpochUtc).TotalSeconds : null;
    private static double? Finite(double? v) => v is { } x && double.IsFinite(x) ? x : null;

    private static SilObservationRefV1[]? DescribeObservations(DecisionStateProvenanceRecord? state)
    {
        if (state?.Evidence is not { } e) return null;
        SilObservationRefV1 Part(string name, FusionComponentEvidence c) => c.Observation is { } o
            ? new(name, c.Mode.ToString(), o.SensorId, o.DataKind.ToString(), SimSeconds(o.CaptureUtc), (state.EvaluatedUtc - o.CaptureUtc).TotalMilliseconds)
            : new(name, c.Mode.ToString(), null, null, null, null);
        return [Part("HorizontalPosition", e.HorizontalPosition), Part("VerticalPosition", e.VerticalPosition), Part("Yaw", e.Yaw), Part("Roll", e.Roll),
            Part("Pitch", e.Pitch), Part("HorizontalVelocity", e.HorizontalVelocity), Part("VerticalVelocity", e.VerticalVelocity), Part("AngularVelocity", e.AngularVelocity)];
    }

    private static SilProposalV1? DescribeProposal(PredictiveMotionTargetProposal? proposal) => proposal is not { } p ? null
        : new(p.SelectedCandidateId, p.CausallyChangedFromReference, p.UsedClassicReferenceFallback, p.FirstDivergentPredictionReason, p.DecisionExplanation)
        {
            Code = p.ReasonCode, ObservationSeconds = SimSeconds(p.ObservationUtc), ObservationAgeMs = p.ObservationAgeSeconds * 1000,
            ObservationAgeLimitMs = p.MaxObservationAgeSeconds * 1000, InjectedDelayMs = p.InjectedDelaySeconds * 1000, EstimateRevision = p.EstimateRevision,
            Considered = [.. p.Considered.Select(c => new SilCandidateV1(c.CandidateId, c.IsReferencePlan, c.CandidateId == p.SelectedCandidateId, c.Status.ToString(), c.Reason,
                Finite(c.PredictedEnergyWh), Finite(c.RemainingEnergyWh), Finite(c.MinObstacleClearanceM)))]
        };

    /// <summary>
    /// Where the twin expects the vehicle at the end of its forecast, if the vehicle does what the twin compared: the reference in Shadow mode, the
    /// selected candidate when it may act. The runtime has no measured uncertainty for it, so none is reported.
    /// </summary>
    private static SilForecastV1[]? DescribeForecasts(RuntimeAutonomyHost host)
    {
        if (host.LastSilProposal is not { ObservationUtc: { } made } p || SimSeconds(made) is not { } from) return null;
        var follows = p.Considered.FirstOrDefault(c => p.CanEmitLiveCommand ? c.CandidateId == p.SelectedCandidateId : c.IsReferencePlan);
        if (follows is not { HorizonSeconds: { } horizon } || !follows.FinalState.IsFinite) return null;
        var end = follows.FinalState;
        Vector3SiV1 V(Vec3 v) => new(v.X, v.Y, v.Z);
        return [new(from, from + horizon, V(end.PositionWorldM), end.Orientation.YawDeg, V(end.LinearVelocityWorldMps), null,
            host.ActiveTwinDynamicsModel?.LearningArm ?? "Fixed", host.ActiveTwinDynamicsModel?.ModelVersion, null)];
    }

    private static SilMissionV2 ReadMission(JsonElement request, string line)
    {
        SilMissionV2? mission = request.TryGetProperty("Version", out var v) && v.TryGetInt32(out int version) ? version switch
        {
            1 when JsonSerializer.Deserialize<SilRouteV1>(line) is { } planar && planar.IsValid() => planar,
            2 => JsonSerializer.Deserialize<SilMissionV2>(line),
            _ => null
        } : null;
        return mission?.IsValid() == true ? mission : throw new InvalidDataException("Invalid SIL route");
    }

    /// <summary>Loads and validates one package and tells which legs the mission gate can authorize for it.</summary>
    private static SilProfileReportV2 DescribeProfile(SilProfileQueryV2 query, string shipped)
    {
        if (query is not { Version: 2, Query: SilProfileQueryV2.ProfileReport } || string.IsNullOrWhiteSpace(query.ProfileId))
            throw new InvalidDataException("Unknown SIL query");
        string root = query.ProfilesRoot is { } own ? Path.GetFullPath(own) : shipped;
        SilProfileReportV2 Broken(string error) => new(2, query.ProfileId, false, [error], [], []);
        VehicleProfile? profile = null;
        string? failure = null;
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            if (!File.Exists(Path.Combine(directory, "manifest.json"))) continue;
            try
            {
                var p = new VehicleProfileJsonLoader().LoadProfile(directory);
                if (p.Identity.ProfileId == query.ProfileId) { profile = p; break; }
            }
            catch (Exception e) when (Path.GetFileName(directory) == query.ProfileId) { failure = e.Message; }
            catch (Exception) { } // Another package in the folder is broken. It does not concern this query.
        }
        if (profile is null) return Broken(failure ?? $"Profile '{query.ProfileId}' was not found in {root}");
        var verdict = VehicleProfileValidator.Validate(profile);

        // The static half of the mission gate itself, so this report and the running mission cannot disagree. Freshness is judged while it runs.
        var platform = PlatformCapabilityEvaluator.EvaluateStatic(profile);
        List<string> Lacks(MissionObjectiveKind objective) =>
            [.. MissionObservabilityGate.CapabilityGaps(MissionObservabilityRequirement.ForObjective(objective), platform).Select(LegGapCode)];
        var horizontal = Lacks(platform.ControlledVerticalMotion.ProfileSupported ? MissionObjectiveKind.ThreeDimensionalWaypoint : MissionObjectiveKind.GlobalWaypoint);
        var vertical = Lacks(MissionObjectiveKind.DepthHold);
        bool aerial = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air;
        SilLegSupportV2 Leg(SilLegKindV2 kind, List<string> lacks, string note) => new(kind, lacks.Count == 0, lacks.Count == 0 ? note : string.Join(", ", lacks));
        string note = aerial ? "VERTICAL_LEG_NO_DEDICATED_SEQUENCE" : "ONLY_FOR_AIRCRAFT";
        var air = aerial ? vertical : ["ONLY_FOR_AIRCRAFT"];
        return new(2, query.ProfileId, verdict.IsValid, verdict.Errors.ToArray(), verdict.Warnings.ToArray(),
        [
            Leg(SilLegKindV2.Waypoint, horizontal, vertical.Count == 0 ? "XYZ" : "XY_ONLY"), Leg(SilLegKindV2.Vertical, vertical, "Z"),
            Leg(SilLegKindV2.Takeoff, air, note), Leg(SilLegKindV2.Land, air, note)
        ]);
    }

    // Short codes of the V2 report. Studio has a text for each of them.
    private static string LegGapCode(MissionCapabilityGap gap) => (gap.Axis, gap.Observation) switch
    {
        ("HorizontalPosition", true) => "NO_HORIZONTAL_POSITION_SENSOR",
        ("HorizontalPosition", false) => "NO_FORWARD_THRUST",
        ("VerticalPosition", true) => "NO_DEPTH_OR_PRESSURE_SENSOR",
        ("VerticalPosition", false) => "NO_VERTICAL_THRUST",
        ("Heading", true) => "NO_IMU",
        ("Heading", false) => "NO_YAW_AUTHORITY",
        _ => gap.Code
    };

    /// <summary>
    /// Gives the mission legs to the task authority in order. Consecutive waypoints of one kind and tolerance without a hold stay one route,
    /// so a planar mission is the same single task as before. The task name selects the gate objective in the Runtime.
    /// </summary>
    private sealed class SilLegSequence(RuntimeAutonomyHost host, SilLegV2[] legs)
    {
        private int _first, _next, _completedBefore;
        private const double DefaultToleranceM = 0.75;
        private bool _done;

        public void Start()
        {
            _first = _next;
            _completedBefore = host.Tasks.LastReport.CompletedTaskCount;
            var leg = legs[_next++];
            TaskDefinition task;
            if (leg.IsVertical)
            {
                var here = host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } store
                    ? new Vec3(store.Current.Pose.X, store.Current.Pose.Y, leg.Z) : new Vec3(0, 0, leg.Z);
                task = new TaskDefinition("StudioDepth", here) { Kind = TaskKind.DiveToDepth, Completion = TaskCompletionCriteria.ForKind(TaskKind.DiveToDepth) with { AcceptanceRadiusM = DefaultToleranceM } };
            }
            else
            {
                bool spatial = leg.Z != 0;
                while (leg.HoldSeconds == 0 && _next < legs.Length && legs[_next] is { IsVertical: false, HoldSeconds: 0 } n && n.Z != 0 == spatial && n.ToleranceM == leg.ToleranceM) _next++;
                task = TaskDefinition.Route("StudioRoute", legs[_first.._next].Select(p => new Vec3(p.X, p.Y, p.Z)));
            }
            // Holds run on the simulation clock of the task manager. The vehicle goes on without a stop only from one waypoint to the next.
            if (leg.HoldSeconds > 0) task.Completion = task.Completion with { Mode = TaskCompletionMode.HoldDurationSatisfied, RequiredHoldSeconds = leg.HoldSeconds };
            else if (!leg.IsVertical && _next < legs.Length && !legs[_next].IsVertical) task.Completion = task.Completion with { PassThroughFinalPoint = true };
            if (task.Completion.PassThroughFinalPoint) task.NextTarget = new Vec3(legs[_next].X, legs[_next].Y, legs[_next].Z);
            if (leg.ToleranceM is { } tolerance) task.Completion = task.Completion with { AcceptanceRadiusM = tolerance };
            host.Tasks.SetTask(task);
        }

        /// <summary>Reads the task report after a step and starts the next leg when the current one has ended.</summary>
        public SilTaskProgressV1 Advance()
        {
            var report = host.Tasks.LastReport;
            bool ended = !_done && report.CompletedTaskCount > _completedBefore;
            int index = _done || ended ? _next - 1 : _first + Math.Max(0, report.CurrentWaypointIndex);
            if (ended)
            {
                if (_next == legs.Length) _done = true;
                else { index = _next; Start(); }
            }
            return new(report.Phase.ToString(), report.Reason, index, legs.Length,
                double.IsFinite(report.DistanceToWaypointM) ? report.DistanceToWaypointM : 0, _done);
        }
    }

    /// <summary>Power model of the SIL session runner (Program.SilSession.cs), summed over the ticks of this run.</summary>
    private sealed class SilEnergyMeter(VehicleProfile profile)
    {
        private readonly bool _steers = profile.Actuation.HasSailAuthority || profile.Actuation.HasRudderAuthority;
        private readonly double _avionicsW = 8.0 + 1.5 * profile.Sensors.Sensors.Count(s => s.IsEnabled);
        private double _propulsion, _servo, _avionics, _rudder;

        public bool HasSail { get; } = profile.Actuation.HasSailAuthority;
        public SilEnergyV1 Total => new(_propulsion, _servo, _avionics);

        public void Add(RuntimeAutonomyStepResult step, double rudderDeg)
        {
            static double Sum(Vec3 v) => Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z);
            double hours = step.DtSeconds / 3600.0;
            double rate = step.DtSeconds > 1e-6 ? Math.Abs(rudderDeg - _rudder) / step.DtSeconds : 0;
            _rudder = rudderDeg;
            _propulsion += (Sum(step.ForceBody) * 3.5 + Sum(step.TorqueBody) * 5.0) * hours;
            _servo += (_steers ? 3.0 + 0.35 * Math.Abs(rudderDeg) + 0.25 * rate : 0) * hours;
            _avionics += _avionicsW * hours;
        }
    }
}

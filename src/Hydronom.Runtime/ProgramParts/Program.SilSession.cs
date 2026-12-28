using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.World.Models;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private sealed record SilWaypointSpec(double X, double Y, double Z);
    private sealed record SilObstacleSpec(string Id, double X, double Y, double Z, double RadiusM);

    /// <summary>
    /// Deterministic, tick-exact production multi-process SIL session runner (<c>--sil-session &lt;config.json&gt;</c>).
    /// Runs the real production <see cref="RuntimeAutonomyHost"/> inside a separate <c>Hydronom.Runtime.dll</c> OS
    /// process connected over binary HydroLink HR/2 to a separate <c>hydrust-host</c> OS process.
    ///
    /// Supports TWO modes (100% backward-compatible):
    /// 1. Fixed-tick micro-experiment mode (<c>SilSession:Ticks</c>, default): emits one JSONL trace record per tick.
    /// 2. Full terminal-state Long-Mission mode (<c>SilSession:LongMission = true</c> or <c>SilSession:Waypoints</c>):
    ///    runs deterministically at accelerated simulation speed (no wall-clock sleep) until a real terminal state
    ///    (<c>MissionCompleted</c>, <c>MissionFailed</c>, <c>MissionAborted</c>, <c>MissionTimeout</c>, or
    ///    <c>EnergyReserveReached</c>), tracking multi-waypoint progress, real obstacle collisions &amp; replanning,
    ///    cumulative battery consumption, cross-track error, control variability, and optional windward tacking.
    /// </summary>
    private static async Task<int> RunSilSessionAsync(string configJsonPath)
    {
        var pipe = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            if (string.IsNullOrWhiteSpace(configJsonPath) || !File.Exists(configJsonPath))
                throw new FileNotFoundException("SIL session config file not found.", configJsonPath);

            string root = AppContext.BaseDirectory;
            var config = new ConfigurationBuilder()
                .SetBasePath(root)
                .AddJsonFile(Path.GetFullPath(configJsonPath), optional: false, reloadOnChange: false)
                .Build();

            int tickMs = Math.Clamp(ReadInt(config, "Runtime:TickMs", 50), 10, 250);
            double dtSec = tickMs / 1000.0;
            bool longMission = ReadBool(config, "SilSession:LongMission", false);
            var waypoints = ReadSilWaypoints(config);
            if (waypoints.Count > 0)
                longMission = true;

            int totalTicks = longMission
                ? Math.Clamp((int)Math.Ceiling(Math.Clamp(ReadDoubleOrDefault(config, "SilSession:MaxSimSeconds", 120.0), 5.0, 1800.0) / dtSec), 1, 100_000)
                : Math.Clamp(ReadInt(config, "SilSession:Ticks", 40), 1, 50_000);

            string taskName = config["SilSession:TaskName"]?.Trim() ?? "HeadingHold";
            double tx = ReadDoubleOrZero(config, "SilSession:TargetX");
            double ty = ReadDoubleOrZero(config, "SilSession:TargetY");
            double tz = ReadDoubleOrZero(config, "SilSession:TargetZ");
            if (waypoints.Count == 0)
                waypoints.Add(new SilWaypointSpec(tx, ty, tz));

            bool autoArm = ReadBool(config, "SilSession:Arm", true);
            bool emitPerTick = ReadBool(config, "SilSession:EmitPerTick", true);
            double arrivalRadiusM = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:ArrivalRadiusM", 1.5), 0.25, 10.0);
            double verticalArrivalRadiusM = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:VerticalArrivalRadiusM", 0.75), 0.15, 5.0);
            double stationHoldSeconds = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:StationHoldSeconds", 0.0), 0.0, 120.0);
            bool enableSailTacking = ReadBool(config, "SilSession:EnableSailTacking", false);
            double sailNoGoHalfAngleDeg = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:SailNoGoHalfAngleDeg", 40.0), 20.0, 65.0);
            double tackLegDurationSec = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:TackLegDurationSec", 10.0), 3.0, 60.0);

            double? initialBatteryWh = ReadOptionalPositiveDouble(config, "SilSession:InitialBatteryWh");
            double minReserveBatteryWh = Math.Max(0.0, ReadDoubleOrDefault(config, "SilSession:MinReserveBatteryWh", 10.0));
            double remainingBatteryWh = initialBatteryWh ?? double.PositiveInfinity;

            double baseCurrentEast = ReadDoubleOrZero(config, "Simulation:CurrentEastMps");
            double baseCurrentNorth = ReadDoubleOrZero(config, "Simulation:CurrentNorthMps");
            double currentOscAmp = ReadDoubleOrZero(config, "SilSession:CurrentOscillationAmpMps");
            double baseWindNorth = ReadDoubleOrZero(config, "Simulation:WindNorthMps");
            double windOscAmp = ReadDoubleOrZero(config, "SilSession:WindOscillationAmpMps");

            double slipStartSec = ReadDoubleOrDefault(config, "SilSession:GroundSlipStartSec", -1.0);
            double slipEndSec = ReadDoubleOrDefault(config, "SilSession:GroundSlipEndSec", -1.0);
            double slipFactor = Math.Clamp(ReadDoubleOrDefault(config, "SilSession:GroundSlipFactor", 0.0), 0.0, 0.75);

            int abortAtTick = ReadInt(config, "SilSession:AbortAtTick", -1);
            var obstacles = ReadSilObstacles(config);

            var clock = new DeterministicSimulationClock(
                DeterministicSimulationClock.DefaultEpochUtc,
                TimeSpan.FromMilliseconds(tickMs));

            await using var host = new RuntimeAutonomyHost(
                config: config,
                timeSource: clock,
                baseDirectory: root,
                startNetworkServers: false);
            await host.InitializeAsync();

            foreach (var obs in obstacles)
            {
                host.WorldModel.Upsert(new HydronomWorldObject
                {
                    Id = obs.Id,
                    Kind = "obstacle",
                    Name = obs.Id,
                    Layer = "mission",
                    X = obs.X,
                    Y = obs.Y,
                    Z = obs.Z,
                    Radius = obs.RadiusM,
                    Width = obs.RadiusM * 2.0,
                    Height = obs.RadiusM * 2.0,
                    IsActive = true,
                    IsBlocking = true
                });
            }

            if (autoArm && !host.CommandServer.TryArmDirect())
                throw new InvalidOperationException("SIL session arming rejected.");

            int wpIdx = 0;
            void AssignTaskForCurrentWaypoint(Vec3 targetPos, string activeTaskName)
            {
                if (!string.IsNullOrWhiteSpace(activeTaskName))
                {
                    // In LongMission mode, keep HoldOnArrive=true so 3D vehicles (VTOL/UUV) maintain
                    // active hover/depth control at target.Z if XY reaches stop radius before Z converges!
                    host.Tasks.SetTask(new TaskDefinition(activeTaskName, targetPos)
                    {
                        HoldOnArrive = longMission
                    });
                }
            }

            var firstWp = waypoints[0];
            AssignTaskForCurrentWaypoint(new Vec3(firstWp.X, firstWp.Y, firstWp.Z), taskName);

            int runtimePid = Process.GetCurrentProcess().Id;
            double prevRudderDeg = 0.0;
            var activeProf = host.ActiveVehicleContext.Profile;
            bool hasSailOrRudder = activeProf is not null &&
                (activeProf.Actuation.HasSailAuthority || activeProf.Actuation.HasRudderAuthority);
            bool hasVerticalAuthority = activeProf?.Actuation.HasVerticalAuthority ?? false;
            bool hasHorizontalGps = activeProf?.Sensors.HasGps ?? true;
            double hullRadiusM = Math.Max(0.25, activeProf?.Physical.CollisionRadiusM ?? 0.45);
            int activeSensorCount = activeProf?.Sensors.Sensors.Count(s => s.IsEnabled) ?? 2;
            string[] unmeasuredEnergyComponents =
            {
                "battery_internal_resistance_loss",
                "esc_switching_thermal_loss",
                "ambient_hull_fouling_power"
            };

            // Long-mission accumulators
            string terminalStatus = longMission ? "MissionTimeout" : "FixedTicksComplete";
            string terminalReason = longMission ? "MISSION_TIMEOUT" : "FIXED_TICKS_COMPLETE";
            int waypointsCompleted = 0;
            double dwellElapsedSec = 0.0;
            double totalPathLengthM = 0.0;
            double prevPosX = 0.0, prevPosY = 0.0, prevPosZ = 0.0;
            bool hasPrevPos = false;
            double segStartX = 0.0, segStartY = 0.0, segStartZ = 0.0;
            double sumXte = 0.0, maxXte = 0.0;
            int xteSamples = 0;
            double totalEnergyWh = 0.0, totalPropWh = 0.0, totalServoWh = 0.0, totalAvioWh = 0.0;
            double sumControlDeltaSq = 0.0;
            double prevFx = 0.0, prevFz = 0.0, prevTz = 0.0;
            bool hasPrevCtrl = false;
            int ctrlDeltaSamples = 0;
            int collisionCount = 0;
            bool inCollisionPrevTick = false;
            int holdPositionTicks = 0;
            int unnecessaryHoldTicks = 0;
            int decisionChangeTicks = 0;
            int ecoCruiseTicks = 0;
            int replanCount = 0;
            bool wasReplanning = false;
            int tackSide = 1;
            double lastTackSwitchSec = 0.0;
            int executedTicks = 0;
            int consecutiveObsBlockedTicks = 0;
            int estimateAvailableTicks = 0;
            int estimateUnavailableTicks = 0;
            int zeroWrenchFailClosedTicks = 0;
            int lastAcceptedEstimateUpdateCount = 0;
            string lastControlMode = "UNKNOWN";
            string lastDecisionReason = "NONE";
            double lastFinalDistM = 0.0;
            int lastHydRustPid = 0;
            string lastTwinHash = "NONE", lastTwinArm = "Fixed", lastTwinVer = "nominal_v1";

            for (int i = 0; i < totalTicks; i++)
            {
                if (abortAtTick >= 0 && i == abortAtTick)
                {
                    host.Tasks.ClearTask();
                    terminalStatus = "MissionAborted";
                    terminalReason = "ABORTED_BY_SCHEDULE";
                    break;
                }

                double simTimeBefore = clock.Elapsed.TotalSeconds;

                // Time-varying ambient disturbances & ground slip schedules
                if (Math.Abs(currentOscAmp) > 1e-6)
                {
                    host.DynamicCurrentEastOverride = baseCurrentEast + currentOscAmp * Math.Sin(simTimeBefore * 0.25);
                    host.DynamicCurrentNorthOverride = baseCurrentNorth + currentOscAmp * Math.Cos(simTimeBefore * 0.19);
                }
                if (Math.Abs(windOscAmp) > 1e-6)
                {
                    host.DynamicWindNorthOverride = baseWindNorth + windOscAmp * Math.Sin(simTimeBefore * 0.18);
                }
                if (slipStartSec >= 0.0 && slipEndSec > slipStartSec && simTimeBefore >= slipStartSec && simTimeBefore <= slipEndSec)
                {
                    host.DynamicGroundSlipFactor = slipFactor;
                }
                else
                {
                    host.DynamicGroundSlipFactor = 0.0;
                }

                if (initialBatteryWh.HasValue)
                    host.CurrentBatteryWhOverride = remainingBatteryWh;

                // Windward sailboat tacking guidance: when direct bearing to waypoint enters the physical no-go zone
                // relative to true wind, steer a real physical close-hauled tack leg (+/- (noGo + 15 deg)) and tack!
                if (longMission && enableSailTacking && wpIdx < waypoints.Count)
                {
                    var curWp = waypoints[wpIdx];
                    var lastState = host.LastStepResult?.State;
                    if (lastState is { } stNow)
                    {
                        double dxWp = curWp.X - stNow.Position.X;
                        double dyWp = curWp.Y - stNow.Position.Y;
                        double distWp = Math.Sqrt(dxWp * dxWp + dyWp * dyWp);
                        double windN = host.DynamicWindNorthOverride ?? baseWindNorth;
                        if (distWp > arrivalRadiusM && Math.Abs(windN) > 0.5)
                        {
                            // Wind blows toward (0, windN), so wind comes FROM (0, -windN)
                            double windFromAngleDeg = Math.Atan2(-windN, 0.0) * (180.0 / Math.PI);
                            double bearingDeg = Math.Atan2(dyWp, dxWp) * (180.0 / Math.PI);
                            double angleToWindDeg = Math.Abs(Math.IEEERemainder(bearingDeg - windFromAngleDeg, 360.0));
                            if (angleToWindDeg < sailNoGoHalfAngleDeg + 5.0)
                            {
                                if (simTimeBefore - lastTackSwitchSec >= tackLegDurationSec)
                                {
                                    tackSide = -tackSide;
                                    lastTackSwitchSec = simTimeBefore;
                                    replanCount++;
                                }
                                double tackHeadingRad = (windFromAngleDeg + tackSide * (sailNoGoHalfAngleDeg + 18.0)) * (Math.PI / 180.0);
                                var tackTarget = new Vec3(
                                    stNow.Position.X + Math.Cos(tackHeadingRad) * 25.0,
                                    stNow.Position.Y + Math.Sin(tackHeadingRad) * 25.0,
                                    curWp.Z);
                                AssignTaskForCurrentWaypoint(tackTarget, taskName);
                            }
                            else
                            {
                                AssignTaskForCurrentWaypoint(new Vec3(curWp.X, curWp.Y, curWp.Z), taskName);
                            }
                        }
                    }
                }

                var step = await host.StepOnceAsync();
                executedTicks++;
                var hr = step.ExternalHydRustResult;
                if (host.ExternalHydRustHostPid is { } hrPidVal) lastHydRustPid = hrPidVal;
                lastControlMode = step.ControlMode;
                lastDecisionReason = host.LastConsumedIntent?.Reason ?? step.ControlMode;

                // BUG-01 fix: represent unavailable fused estimates with explicit nullable JSON fields (null)
                // and explicit availability metadata — NEVER fabricate 0.0 and NEVER emit NaN/Infinity literals.
                double? estX = null, estY = null, estZ = null;
                double? estRollDeg = null, estPitchDeg = null, estYawDeg = null;
                double? estVx = null, estVy = null, estVz = null, estYawRateDeg = null;
                double? estimateConfidence = null;
                string estimateQualitySummary = "UNAVAILABLE";
                int acceptedEstimateUpdates = host.TelemetryPipeline?.StateStore?.AcceptedUpdateCount ?? 0;
                lastAcceptedEstimateUpdateCount = acceptedEstimateUpdates;
                bool estimateAvailable = false;
                string estimateStatus = "Unavailable_NoAcceptedFusionUpdate";

                if (host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } st)
                {
                    var cur = st.Current;
                    estX = FiniteOrNull(cur.Pose.X);
                    estY = FiniteOrNull(cur.Pose.Y);
                    estZ = FiniteOrNull(cur.Pose.Z);
                    estRollDeg = FiniteOrNull(cur.Attitude.RollDeg);
                    estPitchDeg = FiniteOrNull(cur.Attitude.PitchDeg);
                    estYawDeg = FiniteOrNull(cur.Attitude.YawDeg);
                    estVx = FiniteOrNull(cur.Twist.Vx);
                    estVy = FiniteOrNull(cur.Twist.Vy);
                    estVz = FiniteOrNull(cur.Twist.Vz);
                    estYawRateDeg = FiniteOrNull(cur.Twist.YawRateDegSec);
                    estimateConfidence = FiniteOrNull(cur.Confidence);
                    estimateQualitySummary = string.IsNullOrWhiteSpace(cur.QualitySummary) ? "UNKNOWN" : cur.QualitySummary;

                    estimateAvailable =
                        estX.HasValue && estY.HasValue && estZ.HasValue &&
                        estRollDeg.HasValue && estPitchDeg.HasValue && estYawDeg.HasValue &&
                        estVx.HasValue && estVy.HasValue && estVz.HasValue && estYawRateDeg.HasValue;
                    estimateStatus = estimateAvailable ? "Available" : "Unavailable_NonFinite";
                }

                if (estimateAvailable)
                    estimateAvailableTicks++;
                else
                    estimateUnavailableTicks++;

                bool isZeroWrenchNow =
                    Math.Abs(step.LimitReport.Output.Fx) <= 1e-9 &&
                    Math.Abs(step.LimitReport.Output.Fy) <= 1e-9 &&
                    Math.Abs(step.LimitReport.Output.Fz) <= 1e-9 &&
                    Math.Abs(step.LimitReport.Output.Tz) <= 1e-9 &&
                    Math.Abs(step.ForceBody.X) <= 1e-9 &&
                    Math.Abs(step.ForceBody.Y) <= 1e-9 &&
                    Math.Abs(step.ForceBody.Z) <= 1e-9 &&
                    Math.Abs(step.TorqueBody.X) <= 1e-9 &&
                    Math.Abs(step.TorqueBody.Y) <= 1e-9 &&
                    Math.Abs(step.TorqueBody.Z) <= 1e-9;
                if (isZeroWrenchNow)
                    zeroWrenchFailClosedTicks++;

                double propulsionPowerW =
                    (Math.Abs(step.ForceBody.X) + Math.Abs(step.ForceBody.Y) + Math.Abs(step.ForceBody.Z)) * 3.5 +
                    (Math.Abs(step.TorqueBody.X) + Math.Abs(step.TorqueBody.Y) + Math.Abs(step.TorqueBody.Z)) * 5.0;
                double rudderDegNow = host.LastSailRudderDeflectionDeg;
                double rudderRateDegPerSec = step.DtSeconds > 1e-6 ? Math.Abs(rudderDegNow - prevRudderDeg) / step.DtSeconds : 0.0;
                prevRudderDeg = rudderDegNow;
                double servoPowerW = hasSailOrRudder
                    ? 3.0 + 0.35 * Math.Abs(rudderDegNow) + 0.25 * rudderRateDegPerSec
                    : 0.0;
                double avionicsPowerW = 8.0 + 1.5 * activeSensorCount;
                double propulsionEnergyStepWh = propulsionPowerW * step.DtSeconds / 3600.0;
                double servoEnergyStepWh = servoPowerW * step.DtSeconds / 3600.0;
                double avionicsEnergyStepWh = avionicsPowerW * step.DtSeconds / 3600.0;
                double energyStepWh = propulsionEnergyStepWh + servoEnergyStepWh + avionicsEnergyStepWh;

                totalEnergyWh += energyStepWh;
                totalPropWh += propulsionEnergyStepWh;
                totalServoWh += servoEnergyStepWh;
                totalAvioWh += avionicsEnergyStepWh;
                if (initialBatteryWh.HasValue)
                    remainingBatteryWh = Math.Max(0.0, remainingBatteryWh - energyStepWh);

                var proposal = host.LastSilProposal;
                var intent = host.LastConsumedIntent;
                var twinMod = host.ActiveTwinDynamicsModel;
                if (twinMod is not null)
                {
                    lastTwinHash = twinMod.ModelHashSha256;
                    lastTwinVer = twinMod.ModelVersion;
                    lastTwinArm = twinMod.LearningArm;
                }

                // Track path length, XTE, control smoothness, collisions, replans, holds
                double px = step.State.Position.X, py = step.State.Position.Y, pz = step.State.Position.Z;
                if (hasPrevPos)
                {
                    totalPathLengthM += Math.Sqrt(
                        Math.Pow(px - prevPosX, 2) + Math.Pow(py - prevPosY, 2) + Math.Pow(pz - prevPosZ, 2));
                }
                else
                {
                    segStartX = px; segStartY = py; segStartZ = pz;
                    hasPrevPos = true;
                }
                prevPosX = px; prevPosY = py; prevPosZ = pz;

                if (hasPrevCtrl)
                {
                    double dFx = step.ForceBody.X - prevFx;
                    double dFz = step.ForceBody.Z - prevFz;
                    double dTz = step.TorqueBody.Z - prevTz;
                    sumControlDeltaSq += dFx * dFx + dFz * dFz + dTz * dTz;
                    ctrlDeltaSamples++;
                }
                prevFx = step.ForceBody.X; prevFz = step.ForceBody.Z; prevTz = step.TorqueBody.Z;
                hasPrevCtrl = true;

                if (proposal?.CausallyChangedFromReference == true)
                    decisionChangeTicks++;
                if (intent?.Reason == "SIL_ECO_CRUISE_SPEED")
                    ecoCruiseTicks++;
                if (intent?.Kind == ControlIntentKind.HoldPosition)
                {
                    holdPositionTicks++;
                    if (remainingBatteryWh > minReserveBatteryWh + 1.0 && dwellElapsedSec <= 0.0)
                        unnecessaryHoldTicks++;
                }

                bool isReplanningNow = intent is not null &&
                    (intent.Kind == ControlIntentKind.AvoidObstacle ||
                     (intent.Reason?.Contains("detour", StringComparison.OrdinalIgnoreCase) ?? false) ||
                     (intent.Reason?.Contains("bypass", StringComparison.OrdinalIgnoreCase) ?? false) ||
                     (intent.Reason?.Contains("ESCAPE", StringComparison.OrdinalIgnoreCase) ?? false));
                if (isReplanningNow && !wasReplanning)
                    replanCount++;
                wasReplanning = isReplanningNow;

                // Real geometric collision detection against injected world obstacles
                bool inCollisionNow = false;
                foreach (var obs in obstacles)
                {
                    double dObs = Math.Sqrt(Math.Pow(px - obs.X, 2) + Math.Pow(py - obs.Y, 2));
                    if (dObs < hullRadiusM + obs.RadiusM)
                    {
                        inCollisionNow = true;
                        break;
                    }
                }
                if (inCollisionNow && !inCollisionPrevTick)
                    collisionCount++;
                inCollisionPrevTick = inCollisionNow;

                // Active segment cross-track error & waypoint completion check
                var activeWp = waypoints[Math.Min(wpIdx, waypoints.Count - 1)];
                double segDx = activeWp.X - segStartX, segDy = activeWp.Y - segStartY;
                double segLen = Math.Sqrt(segDx * segDx + segDy * segDy);
                if (segLen > 0.25)
                {
                    double xte = Math.Abs((px - segStartX) * segDy - (py - segStartY) * segDx) / segLen;
                    sumXte += xte;
                    if (xte > maxXte) maxXte = xte;
                    xteSamples++;
                }

                double distXY = Math.Sqrt(Math.Pow(px - activeWp.X, 2) + Math.Pow(py - activeWp.Y, 2));
                double distZ = Math.Abs(pz - activeWp.Z);
                lastFinalDistM = Math.Sqrt(distXY * distXY + (hasVerticalAuthority ? distZ * distZ : 0.0));

                if (emitPerTick)
                {
                    var record = new
                    {
                        tick = step.TickIndex,
                        simTimeSec = clock.Elapsed.TotalSeconds,
                        runtimePid,
                        hydRustPid = host.ExternalHydRustHostPid,
                        profileId = step.ActiveProfileId,
                        vehicleId = step.VehicleId,
                        controlMode = step.ControlMode,
                        hydRustCommandCount = host.ExternalHydRustCommandCount,
                        csharpAllocatorCallCount = host.CSharpAllocatorCallCount,
                        physicalOutputCount = host.PhysicalOutputCount,
                        decisionTruthReadCount = host.DualStateSources.DecisionTruthReadCount,
                        outputDomainCode = hr?.OutputDomainCode ?? (byte)0,
                        hydRustFaultLatched = hr?.FaultLatched ?? false,
                        hydRustNeutralized = hr?.Neutralized ?? false,
                        hydRustChannelCount = hr?.ChannelCount ?? (byte)0,
                        hydRustStepNs = hr?.StepElapsedNanoseconds ?? 0UL,
                        hydRustReason = hr?.DiagnosticReason ?? "NONE",
                        activeTwinModelHash = twinMod?.ModelHashSha256 ?? "NONE",
                        activeTwinModelVersion = twinMod?.ModelVersion ?? "nominal_v1",
                        activeTwinModelArm = twinMod?.LearningArm ?? "Fixed",
                        activeTwinModelVehicleId = twinMod?.VehicleId ?? step.VehicleId,
                        activeTwinModelMassKg = twinMod?.MassKg ?? 0.0,
                        activeTwinModelDragX = twinMod?.LinearDragBody.X ?? 0.0,
                        activeTwinModelDragZ = twinMod?.LinearDragBody.Z ?? 0.0,
                        activeTwinModelIzz = twinMod?.InertiaKgM2.Z ?? 0.0,
                        adaptiveControlActive = host.AdaptiveControlActive,
                        predictedTrackEnergyWh = FiniteOrNull(host.LastPredictedTrackEnergyWh),
                        sailRudderDeg = FiniteOrNull(host.LastSailRudderDeflectionDeg),
                        windNorthMps = FiniteOrNull(host.LastWindNorthMps),
                        currentEastMps = FiniteOrNull(host.DynamicCurrentEastOverride ?? baseCurrentEast),
                        currentNorthMps = FiniteOrNull(host.DynamicCurrentNorthOverride ?? baseCurrentNorth),
                        silProposalEvaluated = proposal is not null,
                        silProposalChanged = proposal?.CausallyChangedFromReference ?? false,
                        silProposalCanEmitLive = proposal?.CanEmitLiveCommand ?? false,
                        silProposalCandidateId = proposal?.SelectedCandidateId ?? "NONE",
                        silProposalReason = proposal?.FirstDivergentPredictionReason ?? "NONE",
                        consumedIntentKind = intent?.Kind.ToString() ?? "None",
                        consumedIntentReason = intent?.Reason ?? "NONE",
                        desiredFx = FiniteOrNull(step.LimitReport.Output.Fx),
                        desiredFy = FiniteOrNull(step.LimitReport.Output.Fy),
                        desiredFz = FiniteOrNull(step.LimitReport.Output.Fz),
                        desiredTz = FiniteOrNull(step.LimitReport.Output.Tz),
                        achievedFx = FiniteOrNull(step.ForceBody.X),
                        achievedFy = FiniteOrNull(step.ForceBody.Y),
                        achievedFz = FiniteOrNull(step.ForceBody.Z),
                        achievedTx = FiniteOrNull(step.TorqueBody.X),
                        achievedTy = FiniteOrNull(step.TorqueBody.Y),
                        achievedTz = FiniteOrNull(step.TorqueBody.Z),
                        posX = FiniteOrNull(px),
                        posY = FiniteOrNull(py),
                        posZ = FiniteOrNull(pz),
                        velX = FiniteOrNull(step.State.LinearVelocity.X),
                        velY = FiniteOrNull(step.State.LinearVelocity.Y),
                        velZ = FiniteOrNull(step.State.LinearVelocity.Z),
                        yawDeg = FiniteOrNull(step.State.Orientation.YawDeg),
                        estimateAvailable,
                        estimateStatus,
                        estimateAcceptedUpdateCount = acceptedEstimateUpdates,
                        estimateConfidence,
                        estimateQualitySummary,
                        estX,
                        estY,
                        estZ,
                        estRollDeg,
                        estPitchDeg,
                        estYawDeg,
                        estVx,
                        estVy,
                        estVz,
                        estYawRateDeg,
                        propulsionEnergyStepWh = FiniteOrNull(propulsionEnergyStepWh),
                        servoEnergyStepWh = FiniteOrNull(servoEnergyStepWh),
                        avionicsEnergyStepWh = FiniteOrNull(avionicsEnergyStepWh),
                        energyStepWh = FiniteOrNull(energyStepWh),
                        remainingBatteryWh = initialBatteryWh.HasValue ? FiniteOrNull(remainingBatteryWh) : (double?)null,
                        unmeasuredEnergyComponents
                    };
                    await pipe.WriteLineAsync(JsonSerializer.Serialize(record));
                }

                // Terminal condition evaluation for LongMission mode
                if (longMission)
                {
                    if (hr?.FaultLatched == true)
                    {
                        terminalStatus = "MissionFailed";
                        terminalReason = "HYDRUST_FAULT_LATCHED";
                        break;
                    }
                    if (step.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE")
                    {
                        consecutiveObsBlockedTicks++;
                        // Allow brief sensor startup / low-rate GNSS initial acquisition (e.g. 2 Hz sailboat GNSS)
                        // before declaring sustained observability or estimate loss MissionAborted.
                        if (consecutiveObsBlockedTicks >= 60)
                        {
                            terminalStatus = "MissionAborted";
                            terminalReason = step.ControlMode == "ESTIMATE_UNAVAILABLE"
                                ? "SUSTAINED_ESTIMATE_UNAVAILABLE"
                                : "SUSTAINED_OBSERVABILITY_BLOCKED";
                            break;
                        }
                    }
                    else
                    {
                        consecutiveObsBlockedTicks = 0;
                    }
                    if (initialBatteryWh.HasValue && remainingBatteryWh <= minReserveBatteryWh)
                    {
                        terminalStatus = "EnergyReserveReached";
                        terminalReason = "ENERGY_RESERVE_REACHED";
                        break;
                    }

                    // Waypoint arrival check (for GPS-less UUVs doing depth/heading missions, evaluate depth + commanded heading
                    // relative to origin (0,0) matching AdvancedDecision's GPS-less estimated pose, never leaking unobservable truth XY drift!)
                    bool wpReached;
                    if (!hasHorizontalGps && taskName.Equals("HeadingHold", StringComparison.OrdinalIgnoreCase))
                    {
                        double targetHead = Math.Atan2(activeWp.Y, activeWp.X) * (180.0 / Math.PI);
                        double headErr = Math.Abs(Math.IEEERemainder(step.State.Orientation.YawDeg - targetHead, 360.0));
                        wpReached = distZ <= verticalArrivalRadiusM && headErr <= 10.0;
                    }
                    else
                    {
                        wpReached = distXY <= arrivalRadiusM && (!hasVerticalAuthority || distZ <= verticalArrivalRadiusM);
                    }

                    if (wpReached)
                    {
                        bool isFinalWp = wpIdx == waypoints.Count - 1;
                        if (isFinalWp && stationHoldSeconds > 0.0)
                        {
                            dwellElapsedSec += step.DtSeconds;
                            if (dwellElapsedSec >= stationHoldSeconds)
                            {
                                waypointsCompleted = waypoints.Count;
                                terminalStatus = collisionCount > 0 ? "MissionFailed" : "MissionCompleted";
                                terminalReason = collisionCount > 0 ? "COLLISION_DETECTED" : "MISSION_COMPLETED";
                                break;
                            }
                        }
                        else
                        {
                            waypointsCompleted++;
                            wpIdx++;
                            if (wpIdx >= waypoints.Count)
                            {
                                terminalStatus = collisionCount > 0 ? "MissionFailed" : "MissionCompleted";
                                terminalReason = collisionCount > 0 ? "COLLISION_DETECTED" : "MISSION_COMPLETED";
                                break;
                            }
                            segStartX = px; segStartY = py; segStartZ = pz;
                            var nextWp = waypoints[wpIdx];
                            AssignTaskForCurrentWaypoint(new Vec3(nextWp.X, nextWp.Y, nextWp.Z), taskName);
                        }
                    }
                }
            }

            if (longMission)
            {
                var summaryRecord = new
                {
                    recordType = "mission_summary",
                    terminalStatus,
                    terminalReason,
                    missionCompleted = terminalStatus == "MissionCompleted",
                    waypointsCompleted,
                    waypointsTotal = waypoints.Count,
                    missionDurationSec = FiniteOrNull(clock.Elapsed.TotalSeconds),
                    totalTicks = executedTicks,
                    totalPathLengthM = FiniteOrNull(totalPathLengthM),
                    finalDistanceToTargetM = FiniteOrNull(lastFinalDistM),
                    energyConsumedWh = FiniteOrNull(totalEnergyWh),
                    propulsionEnergyWh = FiniteOrNull(totalPropWh),
                    servoEnergyWh = FiniteOrNull(totalServoWh),
                    avionicsEnergyWh = FiniteOrNull(totalAvioWh),
                    remainingBatteryWh = initialBatteryWh.HasValue ? FiniteOrNull(remainingBatteryWh) : (double?)null,
                    collisionCount,
                    meanCrossTrackErrorM = xteSamples > 0 ? FiniteOrNull(sumXte / xteSamples) : 0.0,
                    maxCrossTrackErrorM = FiniteOrNull(maxXte),
                    controlVariabilityRms = ctrlDeltaSamples > 0 ? FiniteOrNull(Math.Sqrt(sumControlDeltaSq / ctrlDeltaSamples)) : 0.0,
                    holdPositionTicks,
                    unnecessaryHoldTicks,
                    decisionChangeTicks,
                    ecoCruiseTicks,
                    replanCount,
                    estimateAvailableTicks,
                    estimateUnavailableTicks,
                    acceptedEstimateUpdateCount = lastAcceptedEstimateUpdateCount,
                    zeroWrenchFailClosedTicks,
                    lastControlMode,
                    lastDecisionReason,
                    activeTwinModelHash = lastTwinHash,
                    activeTwinModelVersion = lastTwinVer,
                    activeTwinModelArm = lastTwinArm,
                    adaptiveControlActive = host.AdaptiveControlActive,
                    runtimePid,
                    hydRustPid = lastHydRustPid,
                    hydRustCommandCount = host.ExternalHydRustCommandCount,
                    csharpAllocatorCallCount = host.CSharpAllocatorCallCount,
                    physicalOutputCount = host.PhysicalOutputCount,
                    decisionTruthReadCount = host.DualStateSources.DecisionTruthReadCount,
                    unmeasuredEnergyComponents
                };
                await pipe.WriteLineAsync(JsonSerializer.Serialize(summaryRecord));
            }

            await pipe.FlushAsync();
            return 0;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[SIL-SESSION FAILED] {ex}");
            return 1;
        }
    }

    private static List<SilWaypointSpec> ReadSilWaypoints(IConfiguration config)
    {
        var list = new List<SilWaypointSpec>();
        var section = config.GetSection("SilSession:Waypoints");
        foreach (var child in section.GetChildren())
        {
            double x = ReadDoubleOrZero(child, "X");
            double y = ReadDoubleOrZero(child, "Y");
            double z = ReadDoubleOrZero(child, "Z");
            list.Add(new SilWaypointSpec(x, y, z));
        }
        return list;
    }

    private static List<SilObstacleSpec> ReadSilObstacles(IConfiguration config)
    {
        var list = new List<SilObstacleSpec>();
        var section = config.GetSection("SilSession:Obstacles");
        int idx = 0;
        foreach (var child in section.GetChildren())
        {
            string id = child["Id"]?.Trim() ?? $"obs_{idx}";
            double x = ReadDoubleOrZero(child, "X");
            double y = ReadDoubleOrZero(child, "Y");
            double z = ReadDoubleOrZero(child, "Z");
            double r = Math.Max(0.25, ReadDoubleOrDefault(child, "RadiusM", 1.0));
            list.Add(new SilObstacleSpec(id, x, y, z, r));
            idx++;
        }
        return list;
    }

    private static double? FiniteOrNull(double value) =>
        double.IsFinite(value) ? value : null;

    private static double ReadDoubleOrZero(IConfiguration config, string key) =>
        double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : 0.0;

    private static double ReadDoubleOrDefault(IConfiguration config, string key, double fallback) =>
        double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : fallback;

    private static double? ReadOptionalPositiveDouble(IConfiguration config, string key) =>
        double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0.0
            ? value
            : null;
}

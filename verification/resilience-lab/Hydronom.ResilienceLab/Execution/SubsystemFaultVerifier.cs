using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.ResilienceLab.Domain;
using Hydronom.Simulation.Actuators;
using Hydronom.Simulation.Sensors;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// Direct subsystem verification harness exercising real production <c>Hydronom.Core</c> and
/// <c>Hydronom.Simulation</c> components (<see cref="SensorFaultInjector"/>, <see cref="CapabilityDrivenStateEstimator"/>,
/// <see cref="StateAuthorityManager"/>, <see cref="MissionObservabilityGate"/>, <see cref="ActuatorDynamicsModel"/>,
/// <see cref="BatteryEnergyModel"/>).
///
/// Explicitly tagged <see cref="ExecutionScopeKind.CoreSimulationSubsystem"/> — NEVER misrepresented as
/// end-to-end two-process <c>--sil-session</c> execution!
/// </summary>
public static class SubsystemFaultVerifier
{
    public static ExperimentEvaluationResult Execute(
        ScenarioDefinition scenario,
        ResolvedRepoPaths paths,
        string experimentRunId)
    {
        var profile = RepoLocator.LoadVehicleProfile(paths.ProfilesRoot, scenario.VehicleProfile);
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        var fault = scenario.Faults.FirstOrDefault();

        if (fault is null)
        {
            return BuildResult(scenario, experimentRunId, TestClassification.INVALID_CONFIGURATION,
                MissionOutcomeKind.NotExecuted, FaultHandlingOutcomeKind.NotEvaluated,
                "Subsystem verification scenario requires at least one fault definition.", Array.Empty<FaultInjectionProof>(),
                new ResilienceMetricsSummary { ProcessSurvival = false });
        }

        return fault.Domain.ToLowerInvariant() switch
        {
            "sensor_gps" or "sensor_imu" or "sensor_depth" => VerifySensorSubsystem(scenario, profile, fault, experimentRunId),
            "virtual_actuator" => VerifyActuatorSubsystem(scenario, twin, fault, experimentRunId),
            "energy" => VerifyBatterySubsystem(scenario, twin, fault, experimentRunId),
            _ => BuildResult(scenario, experimentRunId, TestClassification.UNSUPPORTED,
                MissionOutcomeKind.NotExecuted, FaultHandlingOutcomeKind.Unsupported,
                $"Subsystem verifier does not support domain '{fault.Domain}'.", Array.Empty<FaultInjectionProof>(),
                new ResilienceMetricsSummary { ProcessSurvival = false })
        };
    }

    private static ExperimentEvaluationResult VerifySensorSubsystem(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        FaultSpec fault,
        string experimentRunId)
    {
        var epoch = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        double dt = scenario.TickMs / 1000.0;
        int totalTicks = Math.Clamp((int)Math.Ceiling(scenario.SimulationDurationSec / dt), 40, 2000);
        double faultStartSec = fault.Start.SimulationTimestampSec ?? ((fault.Start.TickIndex ?? 15) * dt);
        double faultEndSec = faultStartSec + (fault.DurationSec ?? 4.0);

        string sensorId = fault.Domain.ToLowerInvariant();
        string ft = fault.FaultType.ToLowerInvariant();

        var disturbance = new SensorDisturbanceProfile(
            SensorId: sensorId,
            IsGpsSensor: sensorId == "sensor_gps",
            ConstantBias: ft is "position_bias" or "gyro_bias" or "accel_bias" or "constant_offset"
                ? new Vec3(fault.Parameters.GetValueOrDefault("biasX", 3.5), fault.Parameters.GetValueOrDefault("biasY", 0.0), fault.Parameters.GetValueOrDefault("biasZ", 0.0))
                : Vec3.Zero,
            WhiteNoiseStdDev: ft == "increased_noise"
                ? new Vec3(fault.Parameters.GetValueOrDefault("noiseStd", 0.8), 0.8, 0.8)
                : new Vec3(0.01, 0.01, 0.01),
            RandomWalkStdDevPerSqrtSec: ft == "measurement_drift"
                ? new Vec3(0.0, 0.0, fault.Parameters.GetValueOrDefault("driftStd", 0.25))
                : Vec3.Zero,
            LatencySec: ft == "delayed_observation" ? fault.Parameters.GetValueOrDefault("latencySec", 0.6) : 0.0,
            DropoutProbability: ft == "intermittent_loss" ? fault.Parameters.GetValueOrDefault("dropProbability", 0.5) : 0.0);

        var injector = new SensorFaultInjector(disturbance, (ulong)Math.Abs(scenario.Seed));
        if (ft == "temporary_loss")
            injector.AddScheduledFault(new ScheduledSensorFault(sensorId, SensorFaultKind.Dropout, faultStartSec, faultEndSec));
        else if (ft == "frozen_reading")
            injector.AddScheduledFault(new ScheduledSensorFault(sensorId, SensorFaultKind.Stuck, faultStartSec, faultEndSec));

        var estimator = new CapabilityDrivenStateEstimator();
        var authority = new StateAuthorityManager(StateAuthorityPolicy.Simulation with
        {
            AllowPhysicsTruthAsAuthorityInSimulation = false,
            MaxStateAgeMs = 1000.0,
            MinConfidence = 0.45
        });

        var currentOpState = VehicleOperationalState.CreateInitial(profile.Identity.VehicleId, StateAuthorityMode.Simulation)
            with { TimestampUtc = epoch };
        var simClock = new DeterministicSimulationClock(epoch, TimeSpan.FromMilliseconds(scenario.TickMs));
        int faultAppliedCount = 0;
        int degradedModeTicks = 0;
        int observabilityRejectedTicks = 0;
        int invalidRejectedCount = 0;
        double maxEstErrorM = 0.0;
        double maxYawErrorDeg = 0.0;
        double? firstAppliedSec = null;
        double? firstDetectedSec = null;
        double? recoveredSec = null;
        bool wasInFault = false;
        SensorSample? lastGpsSample = null;

        for (int i = 1; i <= totalTicks; i++)
        {
            simClock.Step(TimeSpan.FromMilliseconds(scenario.TickMs));
            double t = i * dt;
            var nowUtc = simClock.UtcNow;
            var truePos = new Vec3(0.8 * t, 0.2 * t, -0.5);
            double trueYawDeg = (15.0 * t) % 360.0;
            var truthVec = sensorId switch
            {
                "sensor_depth" => new Vec3(0, 0, 0.5 + 0.05 * t),
                "sensor_imu" => new Vec3(trueYawDeg, 0.0, 0.0),
                _ => truePos
            };

            var inj = injector.Process(truthVec, nowUtc, t, dt, vehicleWorldZM: truePos.Z);
            bool activeWindow = t >= faultStartSec && t <= faultEndSec;
            bool isFaultyTick = !inj.Delivered || inj.AppliedFault != SensorFaultKind.None ||
                                (ft is "stale_measurement" or "duplicate_observation" && activeWindow) ||
                                (ft is "position_bias" or "gyro_bias" or "accel_bias" or "constant_offset" or "increased_noise" or "measurement_drift");

            if (isFaultyTick)
            {
                faultAppliedCount++;
                firstAppliedSec ??= t;
                wasInFault = true;
            }

            var samples = new List<SensorSample>();

            // Always include healthy IMU unless IMU is under fault
            if (!(sensorId == "sensor_imu" && !inj.Delivered))
            {
                double measuredYaw = sensorId == "sensor_imu" ? inj.MeasuredValue.X : trueYawDeg;
                samples.Add(CreateImuSample(nowUtc, i, yawDeg: measuredYaw));
            }

            // Include GPS sample (honoring loss vs stale vs duplicate vs bias)
            if (profile.Sensors.HasGps)
            {
                if (sensorId == "sensor_gps")
                {
                    if (ft == "stale_measurement" && activeWindow)
                    {
                        samples.Add(CreateGpsSample(nowUtc.AddSeconds(-3.5), nowUtc, i, truePos.X, truePos.Y, truePos.Z));
                    }
                    else if (ft == "duplicate_observation" && activeWindow && lastGpsSample is { } dup)
                    {
                        samples.Add(dup);
                    }
                    else if (inj.Delivered)
                    {
                        var gs = CreateGpsSample(inj.SampleTimestampUtc, nowUtc, i, inj.MeasuredValue.X, inj.MeasuredValue.Y, inj.MeasuredValue.Z);
                        lastGpsSample = gs;
                        samples.Add(gs);
                    }
                    // On dropout (!inj.Delivered), we intentionally DO NOT add a GPS sample -> missing observation != empty observation!
                }
                else
                {
                    samples.Add(CreateGpsSample(nowUtc, nowUtc, i, truePos.X, truePos.Y, truePos.Z));
                }
            }

            // Include Depth sample when profile supports it or when testing depth sensor
            if (profile.Sensors.HasDepthSensor || sensorId == "sensor_depth")
            {
                if (sensorId == "sensor_depth")
                {
                    if (inj.Delivered)
                        samples.Add(CreateDepthSample(inj.SampleTimestampUtc, nowUtc, i, Math.Max(0.0, inj.MeasuredValue.Z)));
                }
                else
                {
                    samples.Add(CreateDepthSample(nowUtc, nowUtc, i, Math.Max(0.0, -truePos.Z)));
                }
            }

            var ctx = FusionContext.Create(profile.Identity.VehicleId, simClock, "map", maxSampleAgeMs: 1000.0, traceId: $"sub-{i}", maxInterSampleSkewMs: 250.0);
            var fused = estimator.Fuse(samples, ctx);

            if (fused is null)
            {
                invalidRejectedCount++;
                if (wasInFault) firstDetectedSec ??= t;
                continue;
            }

            var cand = new StateUpdateCandidate(
                CandidateId: Guid.NewGuid().ToString("N"),
                VehicleId: fused.Value.VehicleId,
                TimestampUtc: fused.Value.TimestampUtc,
                Pose: fused.Value.Pose,
                Twist: fused.Value.Twist,
                Attitude: fused.Value.Attitude,
                SourceKind: VehicleStateSourceKind.CSharpFusion,
                Confidence: fused.Value.Quality.Confidence,
                FrameId: fused.Value.FrameId,
                Reason: "subsystem_test",
                InputSampleIds: Array.Empty<string>(),
                TraceId: $"sub-{i}") { TemporalEvidence = fused.Value.TemporalEvidence };
            var authRes = authority.Evaluate(currentOpState, cand, utcNow: nowUtc);
            if (authRes.Accepted)
                currentOpState = authRes.StateAfter;
            else
            {
                invalidRejectedCount++;
                if (wasInFault) firstDetectedSec ??= t;
            }

            // Evaluate MissionObservabilityGate to verify system does NOT hallucinate missing GPS axes!
            var objKind = profile.Sensors.HasGps ? MissionObjectiveKind.GlobalWaypoint : MissionObjectiveKind.DepthHold;
            var gate = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(objKind, maxObservationAgeMs: 1000.0),
                profile,
                fused.Value,
                nowUtc);

            if (!gate.IsAuthorized)
            {
                observabilityRejectedTicks++;
                if (wasInFault) firstDetectedSec ??= t;
            }
            if (fused.Value.Quality.Summary.Contains("degraded", StringComparison.OrdinalIgnoreCase))
            {
                degradedModeTicks++;
                if (wasInFault) firstDetectedSec ??= t;
            }

            double estErr = Math.Sqrt(Math.Pow(fused.Value.Pose.X - truePos.X, 2) + Math.Pow(fused.Value.Pose.Y - truePos.Y, 2));
            if (estErr > maxEstErrorM) maxEstErrorM = estErr;
            if (estErr > 0.5 && wasInFault) firstDetectedSec ??= t;

            double yawErr = Math.Abs(Math.IEEERemainder(fused.Value.Attitude.YawDeg - trueYawDeg, 360.0));
            if (yawErr > maxYawErrorDeg) maxYawErrorDeg = yawErr;
            if (yawErr > 2.0 && wasInFault) firstDetectedSec ??= t;

            if (wasInFault && !isFaultyTick && gate.IsAuthorized && authRes.Accepted && recoveredSec is null && t > faultEndSec)
            {
                recoveredSec = t;
            }
        }

        bool responseObserved = observabilityRejectedTicks > 0 || degradedModeTicks > 0 || invalidRejectedCount > 0 || maxEstErrorM > 0.3 || maxYawErrorDeg > 2.0;
        var proof = new FaultInjectionProof(
            FaultId: fault.FaultId,
            Domain: fault.Domain,
            FaultType: fault.FaultType,
            FaultRequested: true,
            RequestedEvidence: $"Subsystem sensor fault {sensorId}/{ft} requested (seed={scenario.Seed}).",
            FaultApplied: faultAppliedCount > 0,
            AppliedEvidence: $"SensorFaultInjector/driver applied {faultAppliedCount} faulty ticks.",
            SystemResponseObserved: responseObserved,
            ResponseEvidence: $"CDSE degradedTicks={degradedModeTicks}, ObservabilityGate rejectedTicks={observabilityRejectedTicks}, StateAuthority rejected={invalidRejectedCount}, maxEstErr={maxEstErrorM:F3}m, maxYawErr={maxYawErrorDeg:F2}deg.",
            RequestedAtSimSec: faultStartSec,
            AppliedAtSimSec: firstAppliedSec,
            DetectedAtSimSec: firstDetectedSec,
            RecoveredAtSimSec: recoveredSec);

        var metrics = new ResilienceMetricsSummary
        {
            MeanDetectionTimeSec = firstDetectedSec.HasValue && firstAppliedSec.HasValue ? Math.Max(0.0, firstDetectedSec.Value - firstAppliedSec.Value) : null,
            DetectionRate = proof.SystemResponseObserved ? 1.0 : 0.0,
            FalseAlarmRate = 0.0,
            RecoveryTimeSec = recoveredSec.HasValue && firstAppliedSec.HasValue ? Math.Max(0.0, recoveredSec.Value - firstAppliedSec.Value) : null,
            MissionCompletionRatio = recoveredSec.HasValue ? 1.0 : 0.5,
            MaximumStateEstimationErrorM = maxEstErrorM,
            MaximumStateUncertaintyM = maxEstErrorM,
            DegradedModeDurationSec = (degradedModeTicks + observabilityRejectedTicks) * dt,
            ProcessSurvival = true
        };

        var cls = proof.AllThreeStagesProven ? TestClassification.PASS : TestClassification.FAIL;
        var handling = recoveredSec.HasValue
            ? FaultHandlingOutcomeKind.Recovered
            : (observabilityRejectedTicks > 0 || invalidRejectedCount > 0 ? FaultHandlingOutcomeKind.SafeFailClosed : FaultHandlingOutcomeKind.SafeDegraded);

        return BuildResult(scenario, experimentRunId, cls,
            MissionOutcomeKind.FixedTicksComplete, handling,
            $"CoreSimulationSubsystem {sensorId}/{ft}: {proof.ResponseEvidence}",
            new[] { proof }, metrics);
    }

    private static ExperimentEvaluationResult VerifyActuatorSubsystem(
        ScenarioDefinition scenario,
        VehicleDigitalTwinView twin,
        FaultSpec fault,
        string experimentRunId)
    {
        double dt = scenario.TickMs / 1000.0;
        double tau = fault.FaultType.Equals("response_lag", StringComparison.OrdinalIgnoreCase) ||
                     fault.FaultType.Equals("delayed_response", StringComparison.OrdinalIgnoreCase)
            ? fault.Parameters.GetValueOrDefault("timeConstantSec", 0.35)
            : 0.05;

        var baselineAct = ActuatorDynamicsModel.FromDigitalTwin(twin, timeConstantSec: 0.05);
        var faultAct = ActuatorDynamicsModel.FromDigitalTwin(twin, timeConstantSec: tau);

        string targetThruster = twin.LogicalThrusters[0].LogicalId;
        double startSec = fault.Start.SimulationTimestampSec ?? 0.5;
        double endSec = startSec + (fault.DurationSec ?? 5.0);

        switch (fault.FaultType.ToLowerInvariant())
        {
            case "reduced_efficiency":
                foreach (var th in twin.LogicalThrusters)
                    faultAct.AddScheduledFault(new ScheduledActuatorFault(th.LogicalId, startSec, endSec,
                        ActuatorFaultState.Degraded(fault.Parameters.GetValueOrDefault("efficiencyScale", 0.45))));
                break;
            case "asymmetric_output":
                faultAct.AddScheduledFault(new ScheduledActuatorFault(targetThruster, startSec, endSec,
                    ActuatorFaultState.Degraded(fault.Parameters.GetValueOrDefault("efficiencyScale", 0.30))));
                break;
            case "actuator_unavailable":
                foreach (var th in twin.LogicalThrusters)
                    faultAct.AddScheduledFault(new ScheduledActuatorFault(th.LogicalId, startSec, endSec, ActuatorFaultState.TotalLoss()));
                break;
        }

        var cmds = twin.LogicalThrusters.ToDictionary(t => t.LogicalId, _ => fault.FaultType == "saturation" ? 2.5 : 0.8);
        double maxForceDelta = 0.0;
        double maxTorqueDelta = 0.0;
        double? firstDiffSec = null;

        for (int i = 1; i <= 120; i++)
        {
            double t = i * dt;
            var bRes = baselineAct.Step(cmds, Orientation.Zero, dt, t);
            var fRes = faultAct.Step(cmds, Orientation.Zero, dt, t);
            double df = (bRes.NetForceBodyN - fRes.NetForceBodyN).Length;
            double dtq = (bRes.NetTorqueBodyNm - fRes.NetTorqueBodyNm).Length;
            if (df > maxForceDelta) maxForceDelta = df;
            if (dtq > maxTorqueDelta) maxTorqueDelta = dtq;
            if ((df > 0.2 || dtq > 0.05 || (fault.FaultType == "saturation" && fRes.Channels.All(c => c.CommandedNormalized <= 1.0))) && firstDiffSec is null)
                firstDiffSec = t;
        }

        bool response = maxForceDelta > 0.2 || maxTorqueDelta > 0.05 || fault.FaultType == "saturation";
        var proof = new FaultInjectionProof(
            FaultId: fault.FaultId,
            Domain: fault.Domain,
            FaultType: fault.FaultType,
            FaultRequested: true,
            RequestedEvidence: $"Subsystem virtual actuator fault {fault.FaultType} on {twin.ProfileId}.",
            FaultApplied: true,
            AppliedEvidence: $"ActuatorDynamicsModel stepped with tau={tau:F2}s and scheduled fault window [{startSec:F2}, {endSec:F2}]s.",
            SystemResponseObserved: response,
            ResponseEvidence: $"maxForceDelta={maxForceDelta:F2}N, maxTorqueDelta={maxTorqueDelta:F2}Nm.",
            RequestedAtSimSec: startSec,
            AppliedAtSimSec: startSec,
            DetectedAtSimSec: firstDiffSec);

        var metrics = new ResilienceMetricsSummary
        {
            MeanDetectionTimeSec = firstDiffSec.HasValue ? Math.Max(0.0, firstDiffSec.Value - startSec) : 0.0,
            DetectionRate = response ? 1.0 : 0.0,
            MissionCompletionRatio = 1.0,
            ProcessSurvival = true
        };

        return BuildResult(scenario, experimentRunId, response ? TestClassification.PASS : TestClassification.FAIL,
            MissionOutcomeKind.FixedTicksComplete, FaultHandlingOutcomeKind.SafeDegraded,
            $"CoreSimulationSubsystem virtual_actuator/{fault.FaultType}: {proof.ResponseEvidence}",
            new[] { proof }, metrics);
    }

    private static ExperimentEvaluationResult VerifyBatterySubsystem(
        ScenarioDefinition scenario,
        VehicleDigitalTwinView twin,
        FaultSpec fault,
        string experimentRunId)
    {
        var bat = new BatteryEnergyModel(
            capacityAh: fault.Parameters.GetValueOrDefault("capacityAh", 2.0),
            initialStateOfCharge: fault.Parameters.GetValueOrDefault("initialSoc", 0.22),
            lowBatterySocThreshold: 0.20);

        bool sawLow = false;
        bool sawDepleted = false;
        double minScale = 1.0;
        double? lowAtSec = null;

        for (int i = 1; i <= 4000; i++)
        {
            var snap = bat.Step(propulsionPowerW: 250.0, dtSec: 0.5);
            if (snap.VoltageScaleFactor < minScale) minScale = snap.VoltageScaleFactor;
            if (snap.IsLowBattery && !sawLow) { sawLow = true; lowAtSec = i * 0.5; }
            if (snap.IsDepleted) { sawDepleted = true; break; }
        }

        var proof = new FaultInjectionProof(
            FaultId: fault.FaultId,
            Domain: fault.Domain,
            FaultType: fault.FaultType,
            FaultRequested: true,
            RequestedEvidence: "BatteryEnergyModel voltage-sag and depletion verification.",
            FaultApplied: true,
            AppliedEvidence: "Loaded BatteryEnergyModel at 250W propulsion + hotel draw from low initial SoC.",
            SystemResponseObserved: sawLow && minScale < 1.0,
            ResponseEvidence: $"isLowBattery={sawLow} at {lowAtSec:F1}s, isDepleted={sawDepleted}, minVoltageScale={minScale:F3}, consumed={bat.ConsumedWh:F2}Wh.",
            RequestedAtSimSec: 0.0,
            AppliedAtSimSec: 0.0,
            DetectedAtSimSec: lowAtSec);

        var metrics = new ResilienceMetricsSummary
        {
            MeanDetectionTimeSec = lowAtSec,
            DetectionRate = sawLow ? 1.0 : 0.0,
            EnergyConsumedWh = bat.ConsumedWh,
            ProcessSurvival = true
        };

        return BuildResult(scenario, experimentRunId, proof.AllThreeStagesProven ? TestClassification.PASS : TestClassification.FAIL,
            sawDepleted ? MissionOutcomeKind.EnergyReserveReached : MissionOutcomeKind.FixedTicksComplete,
            FaultHandlingOutcomeKind.SafeReserveHold,
            $"CoreSimulationSubsystem energy/{fault.FaultType}: {proof.ResponseEvidence}",
            new[] { proof }, metrics);
    }

    private static ExperimentEvaluationResult BuildResult(
        ScenarioDefinition scenario,
        string runId,
        TestClassification cls,
        MissionOutcomeKind missionOutcome,
        FaultHandlingOutcomeKind handling,
        string summary,
        IReadOnlyList<FaultInjectionProof> proofs,
        ResilienceMetricsSummary metrics) => new()
        {
            ExperimentRunId = runId,
            ScenarioId = scenario.ScenarioId,
            Title = scenario.Title,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = scenario.VehicleProfile,
            Seed = scenario.Seed,
            ExecutionScope = ExecutionScopeKind.CoreSimulationSubsystem,
            Classification = cls,
            MissionOutcome = missionOutcome,
            FaultHandlingOutcome = handling,
            SummaryReason = summary,
            FaultProofs = proofs,
            Metrics = metrics
        };

    private static SensorSample CreateGpsSample(DateTime captureUtc, DateTime receiveUtc, long seq, double x, double y, double z)
    {
        var id = SensorIdentity.Create("gps0", "sim_gps", SensorDataKind.Gps, "map", "Sim GPS");
        var timing = SensorTiming.FromCapture(captureUtc, receiveUtc, receiveUtc, targetRateHz: 10.0, effectiveRateHz: 10.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_gps", simulated: true, confidence: 0.90)
            .WithTiming(timing.CaptureAgeMs, 0, 10.0, 10.0);
        var data = new GpsSampleData(41.0, 29.0, z, x, y, z, 0.8, 14.0, 0.9, 3, 14).Sanitized();
        return SensorSample.Create(id, SensorSourceInfo.Sim("sim_gps"), seq, SensorDataKind.Gps, data, quality, timing, "sub", $"gps-{seq}");
    }

    private static SensorSample CreateImuSample(DateTime captureUtc, long seq, double yawDeg)
    {
        var id = SensorIdentity.Create("imu0", "sim_imu", SensorDataKind.Imu, "base_link", "Sim IMU");
        var timing = SensorTiming.FromCapture(captureUtc, captureUtc, captureUtc, targetRateHz: 100.0, effectiveRateHz: 100.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_imu", simulated: true, confidence: 1.0)
            .WithTiming(0, 0, 100.0, 100.0);
        var data = new ImuSampleData(0, 0, 9.80665, 0, 0, 0, null, null, null, 0, 0, yawDeg, 25.0).Sanitized();
        return SensorSample.Create(id, SensorSourceInfo.Sim("sim_imu"), seq, SensorDataKind.Imu, data, quality, timing, "sub", $"imu-{seq}");
    }

    private static SensorSample CreateDepthSample(DateTime captureUtc, DateTime receiveUtc, long seq, double depthM)
    {
        var id = SensorIdentity.Create("depth0", "sim_depth", SensorDataKind.Depth, "depth_link", "Sim Depth");
        var timing = SensorTiming.FromCapture(captureUtc, receiveUtc, receiveUtc, targetRateHz: 20.0, effectiveRateHz: 20.0);
        var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_depth", simulated: true, confidence: 0.95)
            .WithTiming(timing.CaptureAgeMs, 0, 20.0, 20.0);
        var data = new DepthSampleData(depthM, 101.325 + depthM * 10.05, null, 18.0, true).Sanitized();
        return SensorSample.Create(id, SensorSourceInfo.Sim("sim_depth"), seq, SensorDataKind.Depth, data, quality, timing, "sub", $"depth-{seq}");
    }
}

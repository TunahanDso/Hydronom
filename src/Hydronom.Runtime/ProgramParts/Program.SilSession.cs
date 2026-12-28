using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;

partial class Program
{
    /// <summary>
    /// Deterministic, tick-exact production multi-process SIL session runner (<c>--sil-session &lt;config.json&gt;</c>).
    /// Runs the real production <see cref="RuntimeAutonomyHost"/> inside a separate <c>Hydronom.Runtime.dll</c> OS
    /// process connected over binary HydroLink HR/2 to a separate <c>hydrust-host</c> OS process, emitting one
    /// structured JSONL trace record per simulation tick to stdout (redirecting diagnostic logs to stderr).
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
            int totalTicks = Math.Clamp(ReadInt(config, "SilSession:Ticks", 40), 1, 50_000);
            string taskName = config["SilSession:TaskName"]?.Trim() ?? "HeadingHold";
            double tx = ReadDoubleOrZero(config, "SilSession:TargetX");
            double ty = ReadDoubleOrZero(config, "SilSession:TargetY");
            double tz = ReadDoubleOrZero(config, "SilSession:TargetZ");
            bool autoArm = ReadBool(config, "SilSession:Arm", true);

            var clock = new DeterministicSimulationClock(
                DeterministicSimulationClock.DefaultEpochUtc,
                TimeSpan.FromMilliseconds(tickMs));

            await using var host = new RuntimeAutonomyHost(
                config: config,
                timeSource: clock,
                baseDirectory: root,
                startNetworkServers: false);
            await host.InitializeAsync();

            if (autoArm && !host.CommandServer.TryArmDirect())
                throw new InvalidOperationException("SIL session arming rejected.");

            if (!string.IsNullOrWhiteSpace(taskName))
                host.Tasks.SetTask(new TaskDefinition(taskName, new Vec3(tx, ty, tz)));

            int runtimePid = Process.GetCurrentProcess().Id;
            double prevRudderDeg = 0.0;
            bool hasSailOrRudder = host.ActiveVehicleContext.Profile is { } prof &&
                (prof.Actuation.HasSailAuthority || prof.Actuation.HasRudderAuthority);
            int activeSensorCount = host.ActiveVehicleContext.Profile?.Sensors.Sensors.Count(s => s.IsEnabled) ?? 2;
            double cfgCurrentEast = ReadDoubleOrZero(config, "Simulation:CurrentEastMps");
            double cfgCurrentNorth = ReadDoubleOrZero(config, "Simulation:CurrentNorthMps");
            string[] unmeasuredEnergyComponents =
            {
                "battery_internal_resistance_loss",
                "esc_switching_thermal_loss",
                "ambient_hull_fouling_power"
            };

            for (int i = 0; i < totalTicks; i++)
            {
                var step = await host.StepOnceAsync();
                var hr = step.ExternalHydRustResult;
                double estX = double.NaN, estY = double.NaN, estZ = double.NaN;
                double estRollDeg = 0.0, estPitchDeg = 0.0, estYawDeg = double.NaN;
                double estVx = double.NaN, estVy = double.NaN, estVz = double.NaN, estYawRateDeg = double.NaN;
                if (host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } st)
                {
                    var cur = st.Current;
                    estX = cur.Pose.X;
                    estY = cur.Pose.Y;
                    estZ = cur.Pose.Z;
                    estRollDeg = cur.Attitude.RollDeg;
                    estPitchDeg = cur.Attitude.PitchDeg;
                    estYawDeg = cur.Attitude.YawDeg;
                    estVx = cur.Twist.Vx;
                    estVy = cur.Twist.Vy;
                    estVz = cur.Twist.Vz;
                    estYawRateDeg = cur.Twist.YawRateDegSec;
                }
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
                var proposal = host.LastSilProposal;
                var intent = host.LastConsumedIntent;
                var twinMod = host.ActiveTwinDynamicsModel;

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
                    predictedTrackEnergyWh = host.LastPredictedTrackEnergyWh,
                    sailRudderDeg = host.LastSailRudderDeflectionDeg,
                    windNorthMps = host.LastWindNorthMps,
                    currentEastMps = cfgCurrentEast,
                    currentNorthMps = cfgCurrentNorth,
                    silProposalEvaluated = proposal is not null,
                    silProposalChanged = proposal?.CausallyChangedFromReference ?? false,
                    silProposalCanEmitLive = proposal?.CanEmitLiveCommand ?? false,
                    silProposalCandidateId = proposal?.SelectedCandidateId ?? "NONE",
                    silProposalReason = proposal?.FirstDivergentPredictionReason ?? "NONE",
                    consumedIntentKind = intent?.Kind.ToString() ?? "None",
                    consumedIntentReason = intent?.Reason ?? "NONE",
                    desiredFx = step.LimitReport.Output.Fx,
                    desiredFy = step.LimitReport.Output.Fy,
                    desiredFz = step.LimitReport.Output.Fz,
                    desiredTz = step.LimitReport.Output.Tz,
                    achievedFx = step.ForceBody.X,
                    achievedFy = step.ForceBody.Y,
                    achievedFz = step.ForceBody.Z,
                    achievedTx = step.TorqueBody.X,
                    achievedTy = step.TorqueBody.Y,
                    achievedTz = step.TorqueBody.Z,
                    posX = step.State.Position.X,
                    posY = step.State.Position.Y,
                    posZ = step.State.Position.Z,
                    velX = step.State.LinearVelocity.X,
                    velY = step.State.LinearVelocity.Y,
                    velZ = step.State.LinearVelocity.Z,
                    yawDeg = step.State.Orientation.YawDeg,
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
                    propulsionEnergyStepWh,
                    servoEnergyStepWh,
                    avionicsEnergyStepWh,
                    energyStepWh,
                    unmeasuredEnergyComponents
                };

                await pipe.WriteLineAsync(JsonSerializer.Serialize(record));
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

    private static double ReadDoubleOrZero(IConfiguration config, string key) =>
        double.TryParse(config[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : 0.0;
}

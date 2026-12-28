using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.AI.SystemId;
using Hydronom.Contracts;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Commissioning;
using Hydronom.Simulation.Commissioning;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-AC-08..14 — Passive calibration, experiment authority &amp; irreversible cancellation,
/// actuator channel effectiveness/delay, Fisher identifiability analysis, 5-family candidate library,
/// information-gain selection, and REAL multi-process closed-loop learning (Runtime + HydRust Host).
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class AutonomousCommissioningAc08To14Tests
{
    private readonly ITestOutputHelper _output;

    public AutonomousCommissioningAc08To14Tests(ITestOutputHelper output) => _output = output;

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static string ResolveHydRustHostBinary(string repoRoot)
    {
        string exe = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string rel = Path.Combine(repoRoot, "hydrust", "target", "release", exe);
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(repoRoot, "hydrust", "target", "debug", exe);
        if (File.Exists(dbg)) return dbg;

        var psi = new ProcessStartInfo("cargo")
        {
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add("--manifest-path");
        psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add("hydrust-host");
        psi.ArgumentList.Add("--locked");
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(120_000);
        Assert.True(p.ExitCode == 0, $"cargo build hydrust-host failed: {err}");
        return dbg;
    }

    [Fact]
    public void HydAc08_PassiveCalibration_RejectsMovingWindowAndClockJump_AndFlagsUnobservableHeading()
    {
        var svc = new PassiveSensorCalibrationService();

        // 1. Clean static gyro window with known bias 0.045 rad/s
        var staticSamples = Enumerable.Range(0, 40)
            .Select(i => new PassiveSensorSample(i * 0.02, 0.045 + ((i % 2 == 0) ? 0.001 : -0.001), 0.0, 0.0))
            .ToArray();
        var staticRep = svc.AnalyzeWindow("imu_1", "gyro_z", "rad/s", "20C_calm", staticSamples, 0.02);
        Assert.True(staticRep.AcceptedStaticWindow);
        Assert.False(staticRep.ClockJumpDetected);
        Assert.InRange(staticRep.EstimatedBias!.Value, 0.044, 0.046);
        Assert.Equal(EvidenceProvenanceKind.Measured, staticRep.Provenance);

        // 2. Moving window MUST NEVER be classified as static!
        var movingSamples = Enumerable.Range(0, 40)
            .Select(i => new PassiveSensorSample(i * 0.02, 0.25, BodySpeedMps: 0.6, BodyAngularRateRadS: 0.1))
            .ToArray();
        var movingRep = svc.AnalyzeWindow("imu_1", "gyro_z", "rad/s", "moving", movingSamples, 0.02);
        Assert.False(movingRep.AcceptedStaticWindow);
        Assert.Null(movingRep.EstimatedBias);
        Assert.Equal("WINDOW_NOT_STATIONARY_REJECTED", movingRep.Reason);

        // 3. Clock jump / regression rejected
        var jumpSamples = staticSamples.ToArray();
        jumpSamples[15] = jumpSamples[15] with { MonotonicSeconds = 0.01 }; // Regression!
        var jumpRep = svc.AnalyzeWindow("imu_1", "gyro_z", "rad/s", "jump", jumpSamples, 0.02);
        Assert.False(jumpRep.AcceptedStaticWindow);
        Assert.True(jumpRep.ClockJumpDetected);

        // 4. Unobservable absolute heading without external reference -> RequiresIndependentReference = true, bias = null
        var headingRep = svc.AnalyzeWindow("mag_1", "yaw_deg", "deg", "calm", staticSamples, 0.02,
            isAbsoluteOrientationOrScaleWithoutReference: true);
        Assert.True(headingRep.AcceptedStaticWindow);
        Assert.True(headingRep.RequiresIndependentReference);
        Assert.Null(headingRep.EstimatedBias);
    }

    [Fact]
    public void HydAc09_ExperimentAuthority_EnforcesMutualExclusion_Budget_Veto_AndIrreversibleCancel()
    {
        var ctrl = new ExperimentAuthorityController();
        var t0 = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var plan = new ExperimentPlanV1(1, "exp-sess-1", "exp_yaw", "mavera-usv-2026", "p1", "m1",
            "Yaw ID", new[] { "SIL" }, MaxDurationSeconds: 2.0, MaxEnergyWh: 0.5,
            ExpiresAtUtc: t0.AddSeconds(30), StopReasons: new[] { "Cancel" }, ExpectedInformationGain: 0.5);

        // Concurrent mission active -> REJECTED!
        Assert.False(ctrl.TryAuthorizeSession(plan, concurrentMissionActive: true, hydRustLocalVetoActive: false, t0, 50, 10, out string r1));
        Assert.Equal("CONCURRENT_MISSION_ACTIVE_REJECTED", r1);

        // Authorize cleanly
        Assert.True(ctrl.TryAuthorizeSession(plan, concurrentMissionActive: false, hydRustLocalVetoActive: false, t0, 50, 10, out _));

        // Out-of-envelope command rejected without breaking authorization
        var overEnv = ctrl.ValidateStepCommand("exp-sess-1", "mavera-usv-2026", forceNormN: 999, torqueNormNm: 2, 0.1, 0.01, t0.AddSeconds(1));
        Assert.False(overEnv.Allowed);
        Assert.Equal("TARGET_EXCEEDS_AUTHORIZED_ENVELOPE", overEnv.Reason);

        // Valid in-envelope step allowed
        var okStep = ctrl.ValidateStepCommand("exp-sess-1", "mavera-usv-2026", forceNormN: 20, torqueNormNm: 4, 0.5, 0.1, t0.AddSeconds(2));
        Assert.True(okStep.Allowed);

        // Operator cancel -> permanently revokes session! Same session can NEVER re-authorize or emit output!
        ctrl.CancelByOperatorOrTakeover(t0.AddSeconds(3));
        Assert.False(ctrl.ValidateStepCommand("exp-sess-1", "mavera-usv-2026", 10, 2, 0.1, 0.01, t0.AddSeconds(4)).Allowed);
        Assert.False(ctrl.TryAuthorizeSession(plan, false, false, t0.AddSeconds(5), 50, 10, out string rReauth));
        Assert.Equal("SESSION_PERMANENTLY_REVOKED_AFTER_CANCEL_OR_VETO", rReauth);

        // Link loss on a new session revokes immediately (no auto-resume!)
        var plan2 = plan with { SessionId = "exp-sess-2" };
        Assert.True(ctrl.TryAuthorizeSession(plan2, false, false, t0.AddSeconds(6), 50, 10, out _));
        ctrl.NotifyLinkLost(t0.AddSeconds(7));
        Assert.False(ctrl.ValidateStepCommand("exp-sess-2", "mavera-usv-2026", 10, 2, 0.1, 0.01, t0.AddSeconds(8)).Allowed);
    }

    [Fact]
    public void HydAc10_ChannelEffectAndDelay_DetectsReversedWiring_Deadband_Lag_AndIndistinguishableCollinearChannels()
    {
        var est = new ChannelEffectAndDelayEstimator();
        const int n = 60;
        const double dt = 0.05;
        var cmd = new double[n];
        for (int k = 0; k < n; k++) cmd[k] = k < 10 ? 0.0 : (k < 20 ? 0.05 : Math.Sin(k * 0.25));

        // Channel A: reversed wiring (-1.8 gain), deadband 0.06, 2-sample (100ms) lag
        var yRev = new double[n];
        for (int k = 2; k < n; k++)
        {
            double u = cmd[k - 2];
            double uEff = Math.Sign(u) * Math.Max(0.0, Math.Abs(u) - 0.06);
            yRev[k] = -1.8 * uEff;
        }

        // Channel B & C: identical collinear excitation (indistinguishable!)
        var yCollinear = cmd.Select(u => 0.9 * u).ToArray();

        var report = est.Estimate(new[]
        {
            new ChannelExcitationTrace("port_thr", dt, cmd, yRev, ExpectedSign: +1.0),
            new ChannelExcitationTrace("twin_a", dt, cmd, yCollinear, ExpectedSign: +1.0),
            new ChannelExcitationTrace("twin_b", dt, cmd, yCollinear, ExpectedSign: +1.0)
        });

        var port = report.Channels.Single(c => c.ChannelId == "port_thr");
        Assert.True(port.ReversedWiringDetected);
        Assert.Equal(-1, port.ObservedSign);
        Assert.InRange(port.EstimatedDelaySeconds, 0.09, 0.11);
        Assert.InRange(port.EstimatedDeadband, 0.04, 0.08);

        // Collinear channels grouped explicitly rather than claiming independent identifiability
        Assert.Single(report.IndistinguishableGroups);
        Assert.NotNull(report.Channels.Single(c => c.ChannelId == "twin_a").IndistinguishableGroupId);
        Assert.Equal(
            report.Channels.Single(c => c.ChannelId == "twin_a").IndistinguishableGroupId,
            report.Channels.Single(c => c.ChannelId == "twin_b").IndistinguishableGroupId);
    }

    [Fact]
    public void HydAc11_IdentifiabilityAnalyzer_RefusesUniqueEstimateForCoScaledMassThrust_AndResolvesWithIndependentReference()
    {
        var analyzer = new IdentifiabilityAnalyzer();

        // Co-scaled Jacobian: a = (T/m) -> d(a)/d(T) and d(a)/d(m) are exact scalar multiples (rank 1 < 2)!
        var jacSingular = new double[20, 2];
        for (int i = 0; i < 20; i++)
        {
            double u = 0.5 + i * 0.2;
            jacSingular[i, 0] = u / 20.0;        // d(a)/d(thrust_scale)
            jacSingular[i, 1] = -u * 1.0 / 400.0; // d(a)/d(mass_kg) -> exact -1/20 multiple!
        }

        var singularRep = analyzer.Analyze(
            new[] { "thrust_scale", "mass_kg" }, new[] { "N/u", "kg" }, jacSingular, 0.02, "surge_0..2mps",
            hasIndependentMassOrForceReference: false);

        Assert.False(singularRep.IsFullRankIdentifiable);
        Assert.Equal(1, singularRep.NumericalRank);
        Assert.All(singularRep.Parameters, p => Assert.False(p.Identifiable));
        Assert.Contains("thrust_scale/mass_kg", singularRep.IdentifiableRatios);

        // Full-rank Jacobian with independent velocity-squared drag term (orthogonal columns -> rank 2!)
        var jacFull = new double[20, 2];
        for (int i = 0; i < 20; i++)
        {
            double v = i * 0.25;
            jacFull[i, 0] = 1.0;        // thrust/mass ratio
            jacFull[i, 1] = -v * v;     // quadratic drag/mass ratio
        }
        var fullRep = analyzer.Analyze(
            new[] { "thrust_over_mass", "quad_drag_over_mass" }, new[] { "m/s^2", "1/m" }, jacFull, 0.02, "surge_0..5mps",
            hasIndependentMassOrForceReference: true);
        Assert.True(fullRep.IsFullRankIdentifiable);
        Assert.Equal(2, fullRep.NumericalRank);
        Assert.All(fullRep.Parameters, p => Assert.True(p.Identifiable && p.CramérRaoStdBound is > 0));
    }

    [Fact]
    public void HydAc12_And_Ac13_FiveFamilyLibraryAndInfoGainSelector_SeparateValidInvalidExperiments_AndStopOnSaturationOrBudget()
    {
        string profilesRoot = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var all = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        var lib = new FamilyExperimentLibrary();

        string[] five =
        {
            "hydronom_usv_mavera_2026",
            "hydronom_uuv_main_2026",
            "hydronom_ugv_arazi_ref",
            "hydronom_vtol_demirag_2026",
            "hydronom_sailboat_yelkin_2026"
        };

        foreach (string id in five)
        {
            var p = all.Single(x => x.Identity.ProfileId == id);
            var cands = lib.BuildCandidates(p, passiveLogsAlreadySufficient: false, ambientWindMps: -3.0);
            Assert.Contains(cands, c => c.Eligible);
            Assert.Contains(cands, c => !c.Eligible);
        }

        // Negative checks: Sailboat rejects surge thruster; UUV without GNSS rejects surge GNSS; VTOL out-of-regime rejects VTOL probe
        var yelkin = all.Single(x => x.Identity.ProfileId == "hydronom_sailboat_yelkin_2026");
        Assert.False(lib.BuildCandidates(yelkin, false, -3.0).Single(c => c.ExperimentId == "exp_surge_drag_step").Eligible);

        var derun = all.Single(x => x.Identity.ProfileId == "hydronom_uuv_main_2026");
        Assert.False(lib.BuildCandidates(derun, false, 0.0).Single(c => c.ExperimentId == "exp_surge_drag_step").Eligible);
        Assert.True(lib.BuildCandidates(derun, false, 0.0).Single(c => c.ExperimentId == "exp_uuv_depth_heave_step").Eligible);

        var demirag = all.Single(x => x.Identity.ProfileId == "hydronom_vtol_demirag_2026");
        Assert.False(lib.BuildCandidates(demirag, false, 0.0, vtolInHoverOrCruiseEnvelope: false)
            .Single(c => c.ExperimentId == "exp_vtol_cruise_regime_probe").Eligible);

        // HYD-AC-13 selector: deterministic tie-break, saturation stop, and budget stop
        var selector = new InformationGainExperimentSelector();
        var tied = new[]
        {
            new ExperimentCandidateScoreInput("exp_b", true, "ELIGIBLE", 0.50, 2.0, 0.1, 0.1),
            new ExperimentCandidateScoreInput("exp_a", true, "ELIGIBLE", 0.50, 2.0, 0.1, 0.1)
        };
        var tiePick = selector.SelectNext(tied, 10.0, 1.0);
        Assert.Equal(ExperimentSelectionStatus.Selected, tiePick.Status);
        Assert.Equal("exp_a", tiePick.SelectedExperimentId); // Deterministic ordinal tie-break!

        var saturated = selector.SelectNext(new[]
        {
            new ExperimentCandidateScoreInput("exp_a", true, "ELIGIBLE", 0.01, 2.0, 0.1, 0.1)
        }, 10.0, 1.0, minInfoGainThreshold: 0.05);
        Assert.Equal(ExperimentSelectionStatus.StopInformationSaturated, saturated.Status);

        var noBudget = selector.SelectNext(tied, remainingDurationSeconds: 0.5, remainingEnergyWh: 1.0);
        Assert.Equal(ExperimentSelectionStatus.StopBudgetExhausted, noBudget.Status);
    }

    [Fact]
    public void HydAc14_Mavera_RealMultiProcess_ObserveSelectExecuteIdentifyLoop_AndRejectsAckWithoutMotion()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");

        var orchestrator = new ClosedLoopLearningOrchestrator();
        var now = new DateTimeOffset(2026, 12, 28, 12, 30, 0, TimeSpan.Zero);

        // 1. Real multi-process execution through Hydronom.Runtime.dll --sil-session + separate hydrust-host OS process!
        ExecutedSilExperimentObservation RunRealMultiProcessExperiment(CandidateExperimentDefinition cand, string corrId, double currentEastMps)
        {
            string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_ac14_{Guid.NewGuid():N}.json");
            var cfg = new
            {
                Simulation = new
                {
                    Mode = "Sim",
                    AllowExternalPoseOverride = false,
                    CurrentEastMps = currentEastMps.ToString(CultureInfo.InvariantCulture)
                },
                SensorSource = new { Type = "None" },
                VehicleProfile = new
                {
                    Enabled = true,
                    ProfilesRoot = profilesRoot,
                    ProfileId = mavera.Identity.ProfileId,
                    VehicleId = mavera.Identity.VehicleId,
                    SensorSource = "Profile"
                },
                Execution = new
                {
                    HydRustHost = new
                    {
                        Enabled = true,
                        ExecutablePath = hydRustExe,
                        ExecutorId = "hydrust-ac14",
                        LocalVirtualArm = true,
                        StepBudgetUs = 4000,
                        ReadTimeoutMs = 2000,
                        SessionId = 9101,
                        SessionEpoch = 1
                    }
                },
                ActiveDigitalTwin = new { Mode = "Shadow", SilEnergyWh = "200" },
                SilSession = new
                {
                    Ticks = 30,
                    TaskName = cand.TaskName,
                    TargetX = cand.TargetX,
                    TargetY = cand.TargetY,
                    TargetZ = cand.TargetZ,
                    Arm = true
                },
                ScenarioRuntime = new { Enabled = false },
                MotorController = new { Type = "Mock" },
                AI = new { Provider = "disabled" },
                Runtime = new
                {
                    TickMs = 50,
                    DecisionStateMode = "EstimatedOnly",
                    EnforceMissionObservability = true,
                    UseSyntheticStateWhenNoExternal = true,
                    Cognition = new { Enabled = false },
                    TelemetrySummary = new
                    {
                        Enabled = true,
                        VehicleId = mavera.Identity.VehicleId,
                        Every = 1,
                        RandomSeed = 1337,
                        EnableDefaultSimSensors = true
                    }
                }
            };
            File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg), Encoding.UTF8);
            try
            {
                var psi = new ProcessStartInfo("dotnet")
                {
                    WorkingDirectory = runtimeBin,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(runtimeDll);
                psi.ArgumentList.Add("--sil-session");
                psi.ArgumentList.Add(cfgPath);
                using var proc = Process.Start(psi)!;
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                bool exited = proc.WaitForExit(30_000);
                if (!exited)
                {
                    proc.Kill(entireProcessTree: true);
                    Assert.Fail($"AC-14 --sil-session timed out for {cand.ExperimentId}");
                }
                string stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                Assert.True(proc.ExitCode == 0, $"AC-14 --sil-session failed: {stderr}");

                var rows = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => JsonDocument.Parse(l).RootElement.Clone())
                    .ToList();
                var last = rows[^1];
                double disp = Math.Sqrt(
                    Math.Pow(last.GetProperty("estX").GetDouble(), 2) +
                    Math.Pow(last.GetProperty("estY").GetDouble(), 2));
                double yawDelta = last.GetProperty("estYawDeg").GetDouble();
                double meanFx = rows.Average(r => Math.Abs(r.GetProperty("achievedFx").GetDouble()));
                double meanTz = rows.Average(r => Math.Abs(r.GetProperty("achievedTz").GetDouble()));

                return new ExecutedSilExperimentObservation(
                    CorrelationId: corrId,
                    ExperimentId: cand.ExperimentId,
                    HydRustAckAccepted: last.GetProperty("hydRustCommandCount").GetInt64() > 0 && !last.GetProperty("hydRustFaultLatched").GetBoolean(),
                    HydRustCommandCount: last.GetProperty("hydRustCommandCount").GetInt64(),
                    CSharpAllocatorCallCount: last.GetProperty("csharpAllocatorCallCount").GetInt64(),
                    PhysicalOutputCount: last.GetProperty("physicalOutputCount").GetInt64(),
                    DecisionTruthReadCount: last.GetProperty("decisionTruthReadCount").GetInt64(),
                    MeasuredDisplacementM: disp,
                    MeasuredYawDeltaDeg: yawDelta,
                    AppliedMeanForceN: meanFx,
                    AppliedMeanTorqueNm: meanTz,
                    ActualDurationSeconds: cand.DurationSeconds,
                    ActualEnergyWh: cand.EstimatedEnergyWh);
            }
            finally
            {
                try { File.Delete(cfgPath); } catch { }
            }
        }

        var summary = orchestrator.RunLoop(
            "ac14-mavera-real", mavera, new ExperimentAuthorityController(),
            (cand, corr) => RunRealMultiProcessExperiment(cand, corr, currentEastMps: 0.0),
            maxTotalDurationSeconds: 10.0, maxTotalEnergyWh: 1.0, now, maxIterations: 3);

        Assert.True(summary.Iterations.Count >= 2, "Expected >=2 real multi-process learning iterations.");
        Assert.All(summary.Iterations, it => Assert.True(it.MotionPhysicallyVerified));
        Assert.True(summary.FinalUncertainty < 0.25);
        Assert.NotNull(summary.IdentifiedYawResponsePerNm);
        Assert.True(summary.IdentifiedYawResponsePerNm!.Value > 0.0);

        // 2. Negative test: ACK received but ZERO physical motion observed -> MUST NOT update model!
        var noMotionSummary = orchestrator.RunLoop(
            "ac14-ack-no-motion", mavera, new ExperimentAuthorityController(),
            (cand, corr) => new ExecutedSilExperimentObservation(
                corr, cand.ExperimentId, HydRustAckAccepted: true, HydRustCommandCount: 20,
                CSharpAllocatorCallCount: 0, PhysicalOutputCount: 0, DecisionTruthReadCount: 0,
                MeasuredDisplacementM: 0.0, MeasuredYawDeltaDeg: 0.0, AppliedMeanForceN: 0.0, AppliedMeanTorqueNm: 0.0,
                ActualDurationSeconds: 1.0, ActualEnergyWh: 0.05),
            maxTotalDurationSeconds: 10.0, maxTotalEnergyWh: 1.0, now);

        Assert.Single(noMotionSummary.Iterations);
        Assert.False(noMotionSummary.Iterations[0].MotionPhysicallyVerified);
        Assert.Null(noMotionSummary.IdentifiedYawResponsePerNm);
        Assert.Equal("UNVERIFIED_MOTION_STOPPED", noMotionSummary.FinalStopReason);

        _output.WriteLine(
            $"HYD-AC-14 real multi-process loop PASS: iterations={summary.Iterations.Count}, finalUncertainty={summary.FinalUncertainty:F3}, identifiedGain={summary.IdentifiedYawResponsePerNm:F2}, stop={summary.FinalStopReason}");
    }
}

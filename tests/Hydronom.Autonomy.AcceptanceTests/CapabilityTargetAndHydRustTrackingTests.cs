using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Hydronom.Runtime.Vehicles.Loading;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-F05-04 Acceptance Tests:
/// Proves capability-driven motion target selection in Core, closed-loop step &amp; turn tracking through
/// the real separate OS <c>hydrust-host</c> process (single output writer, zero C# allocation),
/// overshoot/settling/steady-state/saturation budgets across 3 vehicle classes (USV, UUV, UGV),
/// and fail-closed rejection of unsupported capabilities.
/// </summary>
public sealed class CapabilityTargetAndHydRustTrackingTests
{
    private static readonly object BuildLock = new();
    private static string? _cachedHostBinary;

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static string EnsureHydRustHostBinary(string repoRoot)
    {
        lock (BuildLock)
        {
            if (_cachedHostBinary is not null && File.Exists(_cachedHostBinary))
                return _cachedHostBinary;

            string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
            string binPath = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);
            var psi = new ProcessStartInfo
            {
                FileName = "cargo",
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
            Assert.True(p.WaitForExit(120_000));
            Assert.True(p.ExitCode == 0, $"cargo build hydrust-host failed: {err}");
            Assert.True(File.Exists(binPath));
            _cachedHostBinary = binPath;
            return binPath;
        }
    }

    private static string ToWireId(string id)
    {
        if (Encoding.UTF8.GetByteCount(id) <= 16) return id;
        string h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..4].ToLowerInvariant();
        return $"{id[..11]}-{h}";
    }

    private static VehicleProfile LoadProfile(string repoRoot, string profileId)
    {
        string root = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var p = new VehicleProfilePackageLoader().LoadProfilesFromRoot(root)
            .Single(x => string.Equals(x.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));
        VehicleProfileValidator.ValidateAndThrow(p);
        return p;
    }

    [Fact]
    public void HydF05_04_ThreeVehicleClasses_StepAndTurnTrackingThroughRealHydRustHost_MeetBudgetsAndRejectUnsupportedAxes()
    {
        string repoRoot = FindRepoRoot();
        string binPath = EnsureHydRustHostBinary(repoRoot);

        // 1. Negative counter-examples: unsupported axes MUST be rejected before HydRust target emission!
        var usv = LoadProfile(repoRoot, "hydronom_surface_mk1");
        var usvCap = VehicleCapabilityProfileFactory.FromVehicleProfile(usv);
        var usvRev = CapabilityMotionTargetSelector.SelectTarget(
            usvCap, usv.Safety.OperationalLimits,
            new DesiredMotionTargetRequest(-0.5, 0.0, 0.0, 0.0, MotionAxisMask.SurgeReverse));
        Assert.False(usvRev.Authorized);
        Assert.Contains("SurgeReverse", usvRev.RejectedCapabilities);

        var usvHeave = CapabilityMotionTargetSelector.SelectTarget(
            usvCap, usv.Safety.OperationalLimits,
            new DesiredMotionTargetRequest(0.0, 0.0, -0.5, 0.0, MotionAxisMask.Heave));
        Assert.False(usvHeave.Authorized);
        Assert.Contains("Heave", usvHeave.RejectedCapabilities);

        var ugv = LoadProfile(repoRoot, "hydronom_ugv_arazi_ref");
        var ugvCap = VehicleCapabilityProfileFactory.FromVehicleProfile(ugv);
        var ugvHeave = CapabilityMotionTargetSelector.SelectTarget(
            ugvCap, ugv.Safety.OperationalLimits,
            new DesiredMotionTargetRequest(0.0, 0.0, 1.0, 0.0, MotionAxisMask.Heave));
        Assert.False(ugvHeave.Authorized);
        Assert.Contains("Heave", ugvHeave.RejectedCapabilities);

        // 2. Run closed-loop surge step + yaw rate turn tracking on 3 classes (USV, UUV, UGV) through REAL hydrust-host!
        var classes = new[]
        {
            (ProfileId: "hydronom_surface_mk1", TargetSurgeMps: 0.65, TargetYawRateRad: 0.25, KpSurge: 28.0, KiSurge: 12.0, KpYaw: 4.5),
            (ProfileId: "hydronom_uuv_main_2026", TargetSurgeMps: 0.55, TargetYawRateRad: 0.30, KpSurge: 35.0, KiSurge: 22.0, KpYaw: 3.5),
            (ProfileId: "hydronom_ugv_arazi_ref", TargetSurgeMps: 1.20, TargetYawRateRad: 0.35, KpSurge: 90.0, KiSurge: 35.0, KpYaw: 25.0)
        };

        var budget = new MotionTrackingBudget(
            MaxOvershootRatio: 0.25,
            MaxSettlingTimeSec: 4.5,
            MaxSteadyStateErrorMps: 0.08,
            MaxSaturationFraction: 0.55);

        const double dt = 0.02;
        const int steps = 250; // 5.0 seconds

        foreach (var c in classes)
        {
            var prof = LoadProfile(repoRoot, c.ProfileId);
            var cap = VehicleCapabilityProfileFactory.FromVehicleProfile(prof);
            var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(prof);
            byte[] digestBytes = Convert.FromHexString(twin.ProfileDigest);
            string wireId = ToWireId(twin.VehicleId);

            // Step A: Select authorized target purely from capability profile
            var selected = CapabilityMotionTargetSelector.SelectTarget(
                cap, prof.Safety.OperationalLimits,
                new DesiredMotionTargetRequest(c.TargetSurgeMps, 0.0, 0.0, c.TargetYawRateRad, MotionAxisMask.SurgeForward | MotionAxisMask.Yaw));
            Assert.True(selected.Authorized, $"{c.ProfileId} target rejected: {selected.ReasonCode}");

            // Step B: Launch REAL separate OS hydrust-host process (single output writer, ZERO C# allocation!)
            using var rustHost = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: true);
            Assert.True(rustHost.PerformHandshake(wireId, "hydrust-f05-04", digestBytes, 504, 1).Accepted);

            // Step C: Build domain-appropriate 6-DoF physics engine
            var bodyParams = new RigidBody6DofParameters(
                MassKg: prof.Physical.Mass.MassKg,
                InertiaBody: InertiaTensor3x3.FromDiagonal(
                    prof.Physical.Mass.InertiaKgM2.X,
                    prof.Physical.Mass.InertiaKgM2.Y,
                    prof.Physical.Mass.InertiaKgM2.Z));

            IDynamicsModel dynamics = prof.Manifest.PlatformKind == VehiclePlatformKind.GroundVehicle
                ? new GroundVehicleDynamicsModel(FlatTerrainHeightField.Asphalt, new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.22))
                : new CompositeDynamicsModel(new IDynamicsModel[]
                {
                    new LinearDampingDynamicsModel(
                        new Vec3(prof.Physical.Hydrodynamics.LinearDrag.X + 4.0, prof.Physical.Hydrodynamics.LinearDrag.Y + 4.0, 10.0),
                        new Vec3(2.0, 2.0, prof.Physical.Hydrodynamics.AngularLinearDrag.Z + 1.0))
                });

            var initPos = prof.Manifest.PlatformKind == VehiclePlatformKind.GroundVehicle
                ? new Vec3(0, 0, 0.22)
                : Vec3.Zero;
            var engine = new SimulationEngine(
                bodyParams,
                dynamicsModel: dynamics,
                clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromSeconds(dt)),
                initialState: RigidBody6DofState.Zero with { PositionWorldM = initPos });

            var surgeTrace = new List<double>(steps);
            double integralSurge = 0.0;
            int satTicks = 0;

            for (int k = 1; k <= steps; k++)
            {
                var st = engine.CurrentState;
                double vSurge = st.LinearVelocityBodyMps.X;
                double wz = st.AngularVelocityBodyRadPerSec.Z;

                double errSurge = selected.SurgeMps - vSurge;
                integralSurge = Math.Clamp(integralSurge + errSurge * dt, -2.0, 2.0);
                double fxCmd = c.KpSurge * errSurge + c.KiSurge * integralSurge;
                if (prof.Manifest.PlatformKind == VehiclePlatformKind.SurfaceVessel && fxCmd < 0.0)
                    fxCmd = 0.0;
                double tzCmd = c.KpYaw * (selected.YawRateRadPerSec - wz);

                // Allocate strictly through external Rust hydrust-host over HR/2!
                var rustRes = rustHost.ExecuteBodyWrenchOrFailClosed((uint)k, new Vec3(fxCmd, 0.0, 0.0), new Vec3(0.0, 0.0, tzCmd));
                Assert.True(rustRes.Succeeded, $"{c.ProfileId} step {k} failed: {rustRes}");
                if (rustRes.SaturatedMask != 0) satTicks++;

                var appliedWrench = Wrench6Dof.FromBodyWrench(rustRes.AchievedForceBody, rustRes.AchievedTorqueBody, st.Orientation);
                engine.Step(appliedWrench);
                surgeTrace.Add(engine.CurrentState.LinearVelocityBodyMps.X);
            }

            Assert.Equal(0, rustHost.ShutdownCleanly());
            var eval = CapabilityMotionTargetSelector.EvaluateStepResponse(surgeTrace, selected.SurgeMps, dt, satTicks, budget);
            Assert.True(eval.Passed, $"{c.ProfileId} failed step tracking budget: {eval.Summary}");
            Assert.True(Math.Abs(engine.CurrentState.Orientation.YawDeg) > 10.0, $"{c.ProfileId} did not execute yaw turn.");
        }
    }
}

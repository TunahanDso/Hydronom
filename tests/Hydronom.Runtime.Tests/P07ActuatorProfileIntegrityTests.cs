using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// P07-09: Verifies strict fail-closed actuator profile integrity in HydRustHostProcessExecutor
/// across all 8 vehicle profiles (Profile -> Capability -> DigitalTwinView -> HydroLink ->
/// hydrust-host -> Virtual actuator -> Measured force/torque) and rejects missing/zero thrust
/// capacities on motorized profiles without silent 0.0 N fallback.
/// </summary>
public sealed class P07ActuatorProfileIntegrityTests
{
    private readonly ITestOutputHelper _output;

    public P07ActuatorProfileIntegrityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static string ResolveHydRustHostExe(string repoRoot)
    {
        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string release = Path.Combine(repoRoot, "hydrust", "target", "release", exeName);
        if (File.Exists(release)) return release;
        string debug = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);
        if (File.Exists(debug)) return debug;
        throw new FileNotFoundException("hydrust-host binary not found under hydrust/target.", release);
    }

    [Fact]
    public void AllEightProfiles_ExecuteThroughRealHydRustHost_WithVerifiedNonZeroMotorizedAndZeroSailboatAuthority()
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        string hostExe = ResolveHydRustHostExe(repoRoot);

        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        Assert.Equal(8, profiles.Count);

        ulong sessionBase = 9100;
        foreach (var profile in profiles.OrderBy(p => p.ProfileId, StringComparer.Ordinal))
        {
            var capView = VehicleProfileViewProjector.ProjectCapabilityView(profile);
            var twinView = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
            var channels = HydRustHostProcessExecutor.ResolveHostChannels(profile, twinView);

            Assert.NotEmpty(channels);
            byte[] digestBytes = Convert.FromHexString(twinView.ProfileDigest);
            string wireVehicleId = HydRustHostProcessExecutor.ToWireVehicleId(twinView.VehicleId);

            using var exec = HydRustHostProcessExecutor.Start(
                hostExecutablePath: hostExe,
                vehicleId: wireVehicleId,
                profileDigestSha256: digestBytes,
                thrusters: channels,
                localVirtualArm: true);

            var hs = exec.PerformHandshake(wireVehicleId, $"p07-exec-{++sessionBase}", digestBytes, sessionBase, 1);
            Assert.True(hs.Accepted, $"Handshake failed for {profile.ProfileId} (status={hs.StatusCode})");
            Assert.Equal((byte)channels.Count, hs.ChannelCount);

            // Pick a physically reachable probe wrench matching each vehicle's capability envelope
            bool isSailboat = profile.Actuation.HasSailAuthority && !profile.Actuation.HasAnyActiveThruster;
            bool isVerticalPrimary = !isSailboat &&
                channels.All(c => Math.Abs(c.Direction.Z) > 0.5);

            Vec3 desiredForce = isVerticalPrimary
                ? new Vec3(0.0, 0.0, 20.0)
                : new Vec3(10.0, 0.0, 0.0);
            Vec3 desiredTorque = isVerticalPrimary
                ? new Vec3(0.0, 0.0, 0.0)
                : new Vec3(0.0, 0.0, 2.0);

            var res = exec.ExecuteBodyWrenchOrFailClosed(1, desiredForce, desiredTorque);
            Assert.True(res.Succeeded, $"HydRust execution failed for {profile.ProfileId}: {res.DiagnosticReason}");
            Assert.False(res.FaultLatched);
            Assert.Equal((byte)1, res.OutputDomainCode); // VirtualOnly

            double maxCmdThrust = res.ThrustsNewtons.Length > 0
                ? res.ThrustsNewtons.Max(Math.Abs)
                : 0.0;

            _output.WriteLine(
                $"PROFILE={profile.ProfileId} | kind={profile.Identity.PlatformKind} | ch={channels.Count} | " +
                $"capSurge={capView.CapabilityProfile.PositiveSurgeAuthority:F1}N | " +
                $"reqF=({desiredForce.X:F1},{desiredForce.Y:F1},{desiredForce.Z:F1}) | " +
                $"achF=({res.AchievedForceBody.X:F2},{res.AchievedForceBody.Y:F2},{res.AchievedForceBody.Z:F2}) | " +
                $"achT=({res.AchievedTorqueBody.X:F2},{res.AchievedTorqueBody.Y:F2},{res.AchievedTorqueBody.Z:F2}) | " +
                $"maxChN={maxCmdThrust:F2}");

            if (isSailboat)
            {
                // Yelkin: strictly 0.0 N motor thrust, control surfaces only
                Assert.All(channels, c =>
                {
                    Assert.Equal(0.0, c.MaxForwardThrustN);
                    Assert.Equal(0.0, c.MaxReverseThrustN);
                });
                Assert.Equal(0.0, res.AchievedForceBody.X, precision: 9);
                Assert.Equal(0.0, res.AchievedForceBody.Y, precision: 9);
                Assert.Equal(0.0, res.AchievedForceBody.Z, precision: 9);
            }
            else
            {
                // All 7 motorized profiles MUST produce genuine non-zero virtual force/torque
                double achievedMag = Math.Sqrt(
                    res.AchievedForceBody.X * res.AchievedForceBody.X +
                    res.AchievedForceBody.Y * res.AchievedForceBody.Y +
                    res.AchievedForceBody.Z * res.AchievedForceBody.Z);
                Assert.True(achievedMag > 1.0,
                    $"Motorized profile '{profile.ProfileId}' produced near-zero force ({achievedMag:F4} N) — suspected silent 0 N channel bug.");
                Assert.True(maxCmdThrust > 0.5,
                    $"Motorized profile '{profile.ProfileId}' produced near-zero actuator thrust ({maxCmdThrust:F4} N).");

                // Verify asymmetric reverse clamp when reverse is not supported (e.g., Surface MK1, Quadrotor, Demirağ)
                if (!profile.Actuation.HasReverseAuthority && !isVerticalPrimary)
                {
                    var revRes = exec.ExecuteBodyWrenchOrFailClosed(2, new Vec3(-15.0, 0.0, 0.0), Vec3.Zero);
                    Assert.True(revRes.Succeeded);
                    Assert.True(revRes.AchievedForceBody.X >= -1e-6,
                        $"Non-reversing profile '{profile.ProfileId}' produced negative surge {revRes.AchievedForceBody.X:F3} N.");
                }
            }
        }
    }

    [Fact]
    public void ResolveHostChannels_RejectsMotorizedProfileWithZeroThrustCapacity_NeverFallsBackToZeroNewtons()
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.ProfileId == "hydronom_usv_mavera_2026");

        var validTwin = VehicleProfileViewProjector.ProjectDigitalTwinView(mavera);

        // 1. Motorized thruster with MaxForwardThrustN = 0 -> must throw explicitly naming MaxForwardThrustN
        var zeroThrustProfile = mavera with
        {
            Actuation = mavera.Actuation with
            {
                Thrusters = mavera.Actuation.Thrusters
                    .Select(t => t with { MaxForwardThrustN = 0.0, MaxReverseThrustN = 0.0, CanReverse = false })
                    .ToArray()
            }
        };
        var emptyTwin = validTwin with { LogicalThrusters = Array.Empty<DigitalTwinThrusterSpec>() };

        var exZero = Assert.Throws<InvalidOperationException>(() =>
            HydRustHostProcessExecutor.ResolveHostChannels(zeroThrustProfile, emptyTwin));
        Assert.Contains("ACTUATOR_PROFILE_INTEGRITY_ERROR", exZero.Message);
        Assert.Contains("MaxForwardThrustN", exZero.Message);

        // 2. Valid motorized profile with empty LogicalThrusters in DigitalTwinView -> must NOT fall back to 0 N
        var exEmptyTwin = Assert.Throws<InvalidOperationException>(() =>
            HydRustHostProcessExecutor.ResolveHostChannels(mavera, emptyTwin));
        Assert.Contains("ACTUATOR_PROFILE_INTEGRITY_ERROR", exEmptyTwin.Message);
        Assert.Contains("silent 0.0 N fallback is forbidden", exEmptyTwin.Message);

        // 3. CanReverse=true with MaxReverseThrustN=0 -> must throw naming MaxReverseThrustN
        var badReverseProfile = mavera with
        {
            Actuation = mavera.Actuation with
            {
                Thrusters = mavera.Actuation.Thrusters
                    .Select(t => t with { CanReverse = true, MaxReverseThrustN = 0.0 })
                    .ToArray()
            }
        };
        var exRev = Assert.Throws<InvalidOperationException>(() =>
            HydRustHostProcessExecutor.ResolveHostChannels(badReverseProfile, validTwin));
        Assert.Contains("MaxReverseThrustN", exRev.Message);

        // 4. Zero direction vector -> must throw naming Direction
        var zeroDirProfile = mavera with
        {
            Actuation = mavera.Actuation with
            {
                Thrusters = mavera.Actuation.Thrusters
                    .Select(t => t with { Direction = Vec3.Zero })
                    .ToArray()
            }
        };
        var exDir = Assert.Throws<InvalidOperationException>(() =>
            HydRustHostProcessExecutor.ResolveHostChannels(zeroDirProfile, emptyTwin));
        Assert.Contains("Direction", exDir.Message);

        // 5. Actuation disabled -> must throw ACTUATION_DISABLED
        var disabledActProfile = mavera with
        {
            Actuation = mavera.Actuation with { Enabled = false }
        };
        var exDisabled = Assert.Throws<InvalidOperationException>(() =>
            HydRustHostProcessExecutor.ResolveHostChannels(disabledActProfile, emptyTwin));
        Assert.Contains("ACTUATION_DISABLED", exDisabled.Message);
    }
}

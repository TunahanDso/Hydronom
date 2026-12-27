using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;
using Xunit;

namespace Hydronom.Core.Tests.Vehicles;

public sealed class VehicleProfileValidationTests
{
    private static string FindShippedProfilesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            {
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Hydronom.sln.");
    }

    private static VehicleProfile CreateValidGenericProfile(
        VehiclePlatformKind platformKind = VehiclePlatformKind.GroundVehicle,
        SimMediumKind medium = SimMediumKind.Ground)
    {
        return new VehicleProfile(
            Manifest: new VehicleProfileManifest(
                Schema: VehicleProfileValidator.SupportedSchema,
                ProfileId: "generic_test_vehicle",
                Name: "Generic Test Vehicle",
                Version: "1.0.0",
                PlatformKind: platformKind,
                Includes: new[] { "identity.json", "physical.json", "actuation.json", "sensors.json", "simulation.json", "safety.json" },
                Tags: new Dictionary<string, string>()),
            Identity: new VehicleIdentityProfile(
                ProfileId: "generic_test_vehicle",
                VehicleId: "generic-test-01",
                DisplayName: "Generic Test Vehicle",
                Manufacturer: "Hydronom",
                Model: "UnitTest",
                Revision: "1.0",
                PlatformKind: platformKind,
                Role: "test",
                Description: "Platform-independent test vehicle profile."),
            Physical: new VehiclePhysicalProfile(
                LengthM: 0.8,
                WidthM: 0.5,
                HeightM: 0.35,
                CollisionRadiusM: 0.5,
                Mass: new VehicleMassProperties(15.0, Vec3.Zero, new Vec3(0.4, 0.6, 0.7)),
                Buoyancy: VehicleBuoyancyProfile.Disabled,
                Hydrodynamics: new VehicleHydrodynamicProfile(
                    Enabled: false,
                    LinearDrag: new Vec3(1.0, 1.0, 1.0),
                    QuadraticDrag: new Vec3(0.5, 0.5, 0.5),
                    AngularLinearDrag: new Vec3(0.2, 0.2, 0.2),
                    AngularQuadraticDrag: new Vec3(0.1, 0.1, 0.1),
                    AddedMassSurgeKg: 0.0,
                    AddedMassSwayKg: 0.0,
                    AddedMassHeaveKg: 0.0),
                Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" }),
            Actuation: new VehicleActuationProfile(
                Enabled: true,
                Thrusters: new[]
                {
                    new VehicleThrusterProfile(
                        Id: "drive_left",
                        Name: "Left Drive",
                        Kind: VehicleActuatorKind.Thruster,
                        PositionM: new Vec3(-0.3, 0.2, 0.0),
                        Direction: new Vec3(1.0, 0.0, 0.0),
                        MaxForwardThrustN: 20.0,
                        MaxReverseThrustN: 15.0,
                        CanReverse: true,
                        IsEnabled: true,
                        Channel: "ch1",
                        Tags: new Dictionary<string, string>()),
                    new VehicleThrusterProfile(
                        Id: "drive_right",
                        Name: "Right Drive",
                        Kind: VehicleActuatorKind.Thruster,
                        PositionM: new Vec3(-0.3, -0.2, 0.0),
                        Direction: new Vec3(1.0, 0.0, 0.0),
                        MaxForwardThrustN: 20.0,
                        MaxReverseThrustN: 15.0,
                        CanReverse: true,
                        IsEnabled: true,
                        Channel: "ch2",
                        Tags: new Dictionary<string, string>())
                },
                HasRudder: false,
                HasDifferentialThrust: true,
                HasVectoring: false,
                Tags: new Dictionary<string, string>()),
            Sensors: new VehicleSensorProfile(
                Enabled: true,
                Sensors: new[]
                {
                    new VehicleSensorMount(
                        Id: "imu_primary",
                        Name: "Primary IMU",
                        Kind: VehicleSensorKind.Imu,
                        PositionM: new Vec3(0.0, 0.0, 0.05),
                        RotationDeg: Vec3.Zero,
                        FieldOfViewDeg: 0.0,
                        RangeM: 0.0,
                        UpdateRateHz: 100.0,
                        IsPrimary: true,
                        IsRequiredForAutonomy: true,
                        IsEnabled: true,
                        SourceName: "imu0",
                        Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" })
                },
                Tags: new Dictionary<string, string>()),
            Simulation: new VehicleSimulationProfile(
                Medium: medium,
                PhysicsModel: "generic_6dof_v1",
                DefaultTimeStepSeconds: 0.02,
                MaxSimulationSpeedMps: 5.0,
                MaxSimulationAngularSpeedDegps: 180.0,
                EnableGravity: true,
                EnableBuoyancy: false,
                EnableHydrodynamicDrag: false,
                EnableCollision: true,
                EnableTetherSimulation: false),
            Safety: new VehicleSafetyProfile(
                Enabled: true,
                RequiresEmergencyStop: true,
                RequiresLeakSensor: false,
                RequiresDepthSensor: false,
                RequiresBatteryMonitor: false,
                StopThrustersOnCommsLoss: true,
                SurfaceOnCommsLoss: false,
                HoldPositionOnCommsLoss: false,
                CommsLossTimeoutSeconds: 2.0,
                OperationalLimits: VehicleOperationalLimits.Conservative,
                Tags: new Dictionary<string, string>()),
            FleetRole: null,
            ParentChildLink: null);
    }

    [Fact]
    public void ShippedVehicleProfiles_AllLoadAndPassStrictValidation()
    {
        var profilesRoot = FindShippedProfilesRoot();
        var loader = new VehicleProfileJsonLoader();

        var profiles = loader.LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        Assert.True(profiles.Count >= 3);
        Assert.Contains(profiles, p => p.ProfileId == "hydronom_uuv_main_2026");
        Assert.Contains(profiles, p => p.ProfileId == "hydronom_surface_mk1");
        Assert.Contains(profiles, p => p.ProfileId == "hydronom_mini_rov_2026");

        foreach (var profile in profiles)
        {
            var result = VehicleProfileValidator.Validate(profile);
            Assert.True(result.IsValid, $"Shipped profile '{profile.ProfileId}' failed validation: {string.Join(" | ", result.Errors)}");
        }
    }

    [Fact]
    public void PlatformIndependence_AcceptsGroundAndAerialProfilesWithoutMarineSpecificRules()
    {
        var ugv = CreateValidGenericProfile(VehiclePlatformKind.GroundVehicle, SimMediumKind.Ground);
        var uav = CreateValidGenericProfile(VehiclePlatformKind.AerialVehicle, SimMediumKind.Air);

        Assert.True(ugv.Validate().IsValid);
        Assert.True(uav.Validate().IsValid);
    }

    [Fact]
    public void NegativeMassAndInvalidInertiaAndDrag_AreRejectedWithFieldPaths()
    {
        var baseProfile = CreateValidGenericProfile();

        var negMass = baseProfile with
        {
            Physical = baseProfile.Physical with
            {
                Mass = baseProfile.Physical.Mass with { MassKg = -5.0 }
            }
        };
        var negMassResult = negMass.Validate();
        Assert.False(negMassResult.IsValid);
        Assert.Contains(negMassResult.Errors, e => e.Contains("generic_test_vehicle") && e.Contains("physical.mass.massKg"));

        var zeroInertia = baseProfile with
        {
            Physical = baseProfile.Physical with
            {
                Mass = baseProfile.Physical.Mass with { InertiaKgM2 = new Vec3(0.4, 0.0, 0.7) }
            }
        };
        var inertiaResult = zeroInertia.Validate();
        Assert.False(inertiaResult.IsValid);
        Assert.Contains(inertiaResult.Errors, e => e.Contains("physical.mass.inertiaKgM2"));

        var negDrag = baseProfile with
        {
            Physical = baseProfile.Physical with
            {
                Hydrodynamics = baseProfile.Physical.Hydrodynamics with { LinearDrag = new Vec3(1.0, -0.5, 1.0) }
            }
        };
        var dragResult = negDrag.Validate();
        Assert.False(dragResult.IsValid);
        Assert.Contains(dragResult.Errors, e => e.Contains("physical.hydrodynamics.linearDrag"));
    }

    [Fact]
    public void ZeroThrusterDirectionNegativeThrustAndDuplicateThrusterIds_AreRejected()
    {
        var baseProfile = CreateValidGenericProfile();
        var t0 = baseProfile.Actuation.Thrusters[0];
        var t1 = baseProfile.Actuation.Thrusters[1];

        var zeroDir = baseProfile with
        {
            Actuation = baseProfile.Actuation with
            {
                Thrusters = new[] { t0 with { Direction = Vec3.Zero }, t1 }
            }
        };
        var zeroDirRes = zeroDir.Validate();
        Assert.False(zeroDirRes.IsValid);
        Assert.Contains(zeroDirRes.Errors, e => e.Contains("actuation.thrusters[0].direction"));

        var negThrust = baseProfile with
        {
            Actuation = baseProfile.Actuation with
            {
                Thrusters = new[] { t0 with { MaxForwardThrustN = -10.0 }, t1 }
            }
        };
        var negThrustRes = negThrust.Validate();
        Assert.False(negThrustRes.IsValid);
        Assert.Contains(negThrustRes.Errors, e => e.Contains("actuation.thrusters[0].maxForwardThrustN"));

        var reverseMismatch = baseProfile with
        {
            Actuation = baseProfile.Actuation with
            {
                Thrusters = new[] { t0 with { CanReverse = false, MaxReverseThrustN = 5.0 }, t1 }
            }
        };
        Assert.False(reverseMismatch.Validate().IsValid);

        var dupThruster = baseProfile with
        {
            Actuation = baseProfile.Actuation with
            {
                Thrusters = new[] { t0, t1 with { Id = t0.Id } }
            }
        };
        var dupRes = dupThruster.Validate();
        Assert.False(dupRes.IsValid);
        Assert.Contains(dupRes.Errors, e => e.Contains("actuation.thrusters[1].id") && e.Contains("Duplicate"));
    }

    [Fact]
    public void InvalidSensorMountDuplicateIdsNanInfinityAndInvalidConvention_AreRejected()
    {
        var baseProfile = CreateValidGenericProfile();
        var s0 = baseProfile.Sensors.Sensors[0];

        // Non-finite mount position (NaN) and rotation (Infinity).
        var nanSensor = baseProfile with
        {
            Sensors = baseProfile.Sensors with
            {
                Sensors = new[] { s0 with { PositionM = new Vec3(double.NaN, 0, 0), RotationDeg = new Vec3(0, double.PositiveInfinity, 0) } }
            }
        };
        var nanRes = nanSensor.Validate();
        Assert.False(nanRes.IsValid);
        Assert.Contains(nanRes.Errors, e => e.Contains("sensors.sensors[0].positionM"));
        Assert.Contains(nanRes.Errors, e => e.Contains("sensors.sensors[0].rotationDeg"));

        // Invalid FrameId syntax for sensor id and negative range/zero rate.
        var badMount = baseProfile with
        {
            Sensors = baseProfile.Sensors with
            {
                Sensors = new[] { s0 with { Id = "../bad sensor", RangeM = -1.0, UpdateRateHz = 0.0 } }
            }
        };
        var badMountRes = badMount.Validate();
        Assert.False(badMountRes.IsValid);
        Assert.Contains(badMountRes.Errors, e => e.Contains("sensors.sensors[0].id"));
        Assert.Contains(badMountRes.Errors, e => e.Contains("sensors.sensors[0].rangeM"));
        Assert.Contains(badMountRes.Errors, e => e.Contains("sensors.sensors[0].updateRateHz"));

        // Duplicate sensor IDs.
        var dupSensors = baseProfile with
        {
            Sensors = baseProfile.Sensors with
            {
                Sensors = new[] { s0, s0 }
            }
        };
        var dupRes = dupSensors.Validate();
        Assert.False(dupRes.IsValid);
        Assert.Contains(dupRes.Errors, e => e.Contains("sensors.sensors[1].id") && e.Contains("Duplicate"));

        // Invalid coordinate convention tag.
        var badConv = baseProfile with
        {
            Physical = baseProfile.Physical with
            {
                Tags = new Dictionary<string, string> { ["coordinateConvention"] = "LEFT_HANDED_XYZ" }
            }
        };
        var badConvRes = badConv.Validate();
        Assert.False(badConvRes.IsValid);
        Assert.Contains(badConvRes.Errors, e => e.Contains("physical.tags.coordinateConvention"));

        // Capability-driven safety mismatch (requiresDepthSensor=true without depth sensor).
        var missingCap = baseProfile with
        {
            Safety = baseProfile.Safety with { RequiresDepthSensor = true }
        };
        var capRes = missingCap.Validate();
        Assert.False(capRes.IsValid);
        Assert.Contains(capRes.Errors, e => e.Contains("safety.requiresDepthSensor"));
    }

    [Fact]
    public void StrictLoader_RejectsEmptyJsonMalformedJsonAndInvalidProfileAtStartup()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "hydronom-profile-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var shippedUuv = Path.Combine(FindShippedProfilesRoot(), "hydronom_uuv_main_2026");
            var loader = new VehicleProfileJsonLoader();

            // 1. Empty JSON object '{}' in physical.json must be rejected (no silent defaulting).
            var emptyPhysicalDir = CopyProfileDirectory(shippedUuv, Path.Combine(tempRoot, "empty_physical"));
            File.WriteAllText(Path.Combine(emptyPhysicalDir, "physical.json"), "{}");
            Assert.Throws<InvalidDataException>(() => loader.LoadProfile(emptyPhysicalDir));

            // 2. Malformed JSON syntax in actuation.json must be rejected.
            var corruptActuationDir = CopyProfileDirectory(shippedUuv, Path.Combine(tempRoot, "corrupt_actuation"));
            File.WriteAllText(Path.Combine(corruptActuationDir, "actuation.json"), "{ \"enabled\": true, BROKEN");
            Assert.Throws<InvalidDataException>(() => loader.LoadProfile(corruptActuationDir));

            // 3. Negative mass in physical.json must throw VehicleProfileValidationException BEFORE sanitization.
            var negMassDir = CopyProfileDirectory(shippedUuv, Path.Combine(tempRoot, "neg_mass"));
            var physicalText = File.ReadAllText(Path.Combine(negMassDir, "physical.json"))
                .Replace("\"massKg\": 13.5", "\"massKg\": -13.5");
            File.WriteAllText(Path.Combine(negMassDir, "physical.json"), physicalText);
            var ex = Assert.Throws<VehicleProfileValidationException>(() => loader.LoadProfile(negMassDir));
            Assert.Contains("physical.mass.massKg", ex.Message);

            // 4. Startup directory discovery (failOnInvalid=true) must reject root containing any invalid profile.
            Assert.ThrowsAny<Exception>(() => loader.LoadProfilesFromRoot(tempRoot, failOnInvalid: true));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static string CopyProfileDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*.json"))
        {
            File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), overwrite: true);
        }

        return destinationDir;
    }
}

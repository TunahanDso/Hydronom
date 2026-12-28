using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;
using Hydronom.Data.Archive;
using Hydronom.Data.Datasets;
using Hydronom.Data.Versioning;
using Xunit;

namespace Hydronom.Data.Tests;

public sealed class ConfigurationHistoryAndDatasetTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 1, 10, 0, 0, DateTimeKind.Utc);

    private static VehicleProfile CreateSampleProfile(double massKg = 12.0, double maxThrustN = 22.0, bool includeDepthSensor = false)
    {
        var sensors = new List<VehicleSensorMount>
        {
            new(
                Id: "imu0",
                Name: "Primary IMU",
                Kind: VehicleSensorKind.Imu,
                PositionM: Vec3.Zero,
                RotationDeg: Vec3.Zero,
                FieldOfViewDeg: 0.0,
                RangeM: 0.0,
                UpdateRateHz: 50.0,
                IsPrimary: true,
                IsRequiredForAutonomy: true,
                IsEnabled: true,
                SourceName: "imu0",
                Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" }),
            new(
                Id: "gps0",
                Name: "Primary GPS",
                Kind: VehicleSensorKind.Gps,
                PositionM: new Vec3(0, 0, 0.2),
                RotationDeg: Vec3.Zero,
                FieldOfViewDeg: 0.0,
                RangeM: 0.0,
                UpdateRateHz: 5.0,
                IsPrimary: true,
                IsRequiredForAutonomy: true,
                IsEnabled: true,
                SourceName: "gps0",
                Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" })
        };

        if (includeDepthSensor)
        {
            sensors.Add(new VehicleSensorMount(
                Id: "depth0",
                Name: "Depth Sensor",
                Kind: VehicleSensorKind.DepthSensor,
                PositionM: new Vec3(0, 0, -0.05),
                RotationDeg: Vec3.Zero,
                FieldOfViewDeg: 0.0,
                RangeM: 30.0,
                UpdateRateHz: 20.0,
                IsPrimary: true,
                IsRequiredForAutonomy: false,
                IsEnabled: true,
                SourceName: "depth0",
                Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" }));
        }

        return new VehicleProfile(
            Manifest: new VehicleProfileManifest(
                Schema: VehicleProfileValidator.SupportedSchema,
                ProfileId: "mavera_test_v1",
                Name: "Mavera Test USV",
                Version: "1.0.0",
                PlatformKind: VehiclePlatformKind.SurfaceVessel,
                Includes: new[] { "identity.json", "physical.json", "actuation.json", "sensors.json", "simulation.json", "safety.json" },
                Tags: new Dictionary<string, string>()),
            Identity: new VehicleIdentityProfile(
                ProfileId: "mavera_test_v1",
                VehicleId: "mavera-01",
                DisplayName: "Mavera Test USV",
                Manufacturer: "Hydronom",
                Model: "Mavera",
                Revision: "1.0",
                PlatformKind: VehiclePlatformKind.SurfaceVessel,
                Role: "usv",
                Description: "Test USV profile for configuration history."),
            Physical: new VehiclePhysicalProfile(
                LengthM: 1.2,
                WidthM: 0.55,
                HeightM: 0.35,
                CollisionRadiusM: 0.65,
                Mass: new VehicleMassProperties(massKg, Vec3.Zero, new Vec3(0.75, 1.35, 1.60)),
                Buoyancy: VehicleBuoyancyProfile.Disabled,
                Hydrodynamics: new VehicleHydrodynamicProfile(
                    Enabled: true,
                    LinearDrag: new Vec3(5.0, 16.0, 0.0),
                    QuadraticDrag: new Vec3(10.0, 32.0, 0.0),
                    AngularLinearDrag: new Vec3(0.0, 0.0, 2.8),
                    AngularQuadraticDrag: new Vec3(0.0, 0.0, 5.5),
                    AddedMassSurgeKg: 1.0,
                    AddedMassSwayKg: 2.0,
                    AddedMassHeaveKg: 0.0),
                Tags: new Dictionary<string, string> { ["coordinateConvention"] = "FLU" }),
            Actuation: new VehicleActuationProfile(
                Enabled: true,
                Thrusters: new[]
                {
                    new VehicleThrusterProfile(
                        Id: "left",
                        Name: "Left Thruster",
                        Kind: VehicleActuatorKind.Propeller,
                        PositionM: new Vec3(-0.45, -0.18, -0.05),
                        Direction: new Vec3(1, 0, 0),
                        MaxForwardThrustN: maxThrustN,
                        MaxReverseThrustN: 0.0,
                        CanReverse: false,
                        IsEnabled: true,
                        Channel: "pwm_1",
                        Tags: new Dictionary<string, string>()),
                    new VehicleThrusterProfile(
                        Id: "right",
                        Name: "Right Thruster",
                        Kind: VehicleActuatorKind.Propeller,
                        PositionM: new Vec3(-0.45, 0.18, -0.05),
                        Direction: new Vec3(1, 0, 0),
                        MaxForwardThrustN: maxThrustN,
                        MaxReverseThrustN: 0.0,
                        CanReverse: false,
                        IsEnabled: true,
                        Channel: "pwm_2",
                        Tags: new Dictionary<string, string>())
                },
                HasRudder: false,
                HasDifferentialThrust: true,
                HasVectoring: false,
                Tags: new Dictionary<string, string>()),
            Sensors: new VehicleSensorProfile(
                Enabled: true,
                Sensors: sensors,
                Tags: new Dictionary<string, string>()),
            Simulation: new VehicleSimulationProfile(
                Medium: SimMediumKind.SurfaceWater,
                PhysicsModel: "surface_6dof_v1",
                DefaultTimeStepSeconds: 0.02,
                MaxSimulationSpeedMps: 3.0,
                MaxSimulationAngularSpeedDegps: 120.0,
                EnableGravity: true,
                EnableBuoyancy: false,
                EnableHydrodynamicDrag: true,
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

    private static string CreateSealedRunArchive(
        string rootDir,
        string runId,
        string vehicleId,
        string profileId,
        string profileDigest,
        string scenarioId,
        ulong seed,
        int frameCount = 5)
    {
        var archiveDir = Path.Combine(rootDir, runId);
        var metadata = new RunArchiveMetadata(
            RunId: runId,
            VehicleId: vehicleId,
            ProfileId: profileId,
            ProfileDigest: profileDigest,
            ScenarioId: scenarioId,
            ScenarioDigest: Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scenarioId))).ToLowerInvariant(),
            GitCommitSha: "test-sha-f13-03",
            SoftwareVersion: "0.3.0-test",
            RandomSeed: seed,
            ClockDomain: ClockDomainV1.Simulation,
            CreatedUtc: EpochUtc,
            Tags: new Dictionary<string, string> { ["suite"] = "HYD-F13-03" });

        using var writer = new HydronomRunArchiveWriter(archiveDir, metadata, overwriteExisting: true);
        var prov = new DomainProvenanceV1
        {
            SchemaVersion = DomainProvenanceV1.Version,
            SchemaId = DomainProvenanceV1.SchemaIdValue,
            SourceDomain = DataSourceDomainV1.SimulationEstimated,
            ClockDomain = ClockDomainV1.Simulation,
            IsSimulated = true,
            IsReplay = false,
            SourceSystem = "hyd_f13_03_test"
        };

        for (int i = 1; i <= frameCount; i++)
        {
            var ts = new DateTimeOffset(EpochUtc.AddMilliseconds(i * 100), TimeSpan.Zero);
            var motion = new VehicleMotionV1
            {
                SchemaVersion = VehicleMotionV1.Version,
                SchemaId = VehicleMotionV1.SchemaIdValue,
                VehicleId = vehicleId,
                Provenance = prov,
                SampleTimestampUtc = ts,
                ReferenceFrameId = "odom",
                BodyFrameId = "base_link",
                ReferenceConvention = "ENU",
                BodyConvention = "FLU",
                PositionUnit = "m",
                LinearVelocityUnit = "m/s",
                AngularVelocityUnit = "rad/s",
                PositionM = new Vector3SiV1(i * 0.25, 0.0, 0.0),
                Orientation = new QuaternionV1(1, 0, 0, 0),
                LinearVelocityMps = new Vector3SiV1(0.5, 0, 0),
                AngularVelocityRadPerSec = new Vector3SiV1(0, 0, 0)
            };

            writer.AppendTelemetry(TelemetryEnvelopeV1.Wrap(
                messageId: $"{runId}-{i}",
                vehicleId: vehicleId,
                sequence: i,
                provenance: prov,
                domainTimestampUtc: ts,
                payloadSchemaId: VehicleMotionV1.SchemaIdValue,
                payloadSchemaVersion: VehicleMotionV1.Version,
                payload: motion,
                simulationElapsedSeconds: i * 0.1));
        }

        writer.Seal();
        return archiveDir;
    }

    [Fact]
    public void HydF13_03_VehicleConfigurationHistory_TracksExactDiffs_VerifiesPersistence_AndRejectsInvalidOrTamperedData()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hyd_f13_03_hist_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string ledgerPath = Path.Combine(tempDir, "history.json");

        try
        {
            var store = new VehicleConfigurationHistoryStore("mavera_test_v1");

            var rev1 = store.RecordRevision(CreateSampleProfile(massKg: 12.0, maxThrustN: 22.0, includeDepthSensor: false),
                EpochUtc, "engineer-a", "Baseline profile", out bool unchanged1);
            Assert.False(unchanged1);
            Assert.Equal(1, rev1.RevisionIndex);
            Assert.Null(rev1.ParentProfileDigestSha256);

            // Recording identical profile is deduplicated without adding a phantom revision
            var dup = store.RecordRevision(CreateSampleProfile(massKg: 12.0, maxThrustN: 22.0, includeDepthSensor: false),
                EpochUtc.AddMinutes(1), "engineer-a", "No-op save", out bool unchangedDup);
            Assert.True(unchangedDup);
            Assert.Equal(rev1.ProfileDigestSha256, dup.ProfileDigestSha256);
            Assert.Single(store.Revisions);

            // Modify mass, thrust, and add depth sensor -> exact diffs recorded
            var rev2 = store.RecordRevision(CreateSampleProfile(massKg: 14.5, maxThrustN: 26.0, includeDepthSensor: true),
                EpochUtc.AddMinutes(5), "engineer-b", "Payload upgrade + depth sensor", out bool unchanged2);
            Assert.False(unchanged2);
            Assert.Equal(2, rev2.RevisionIndex);
            Assert.Equal(rev1.ProfileDigestSha256, rev2.ParentProfileDigestSha256);
            Assert.Contains(rev2.DiffsFromParent, d => d.ParameterPath.Contains("massKg") && d.ChangeKind == ParameterChangeKind.Modified && d.OldValue == "12" && d.NewValue == "14.5");
            Assert.Contains(rev2.DiffsFromParent, d => d.ParameterPath.Contains("thrusters[0].maxForwardThrustN") && d.ChangeKind == ParameterChangeKind.Modified);
            Assert.Contains(rev2.DiffsFromParent, d => d.ParameterPath.Contains("sensors[2].id") && d.ChangeKind == ParameterChangeKind.Added);

            // Direct cross-revision diff matches
            var directDiff = store.DiffRevisions(rev1.ProfileDigestSha256, rev2.ProfileDigestSha256);
            Assert.Equal(rev2.DiffsFromParent.Count, directDiff.Count);

            // Negative: invalid profile (negative mass) is rejected fail-closed
            Assert.ThrowsAny<Exception>(() =>
                store.RecordRevision(CreateSampleProfile(massKg: -5.0), EpochUtc.AddMinutes(10), "engineer-b", "Bad mass", out _));
            Assert.Equal(2, store.Revisions.Count);

            // Save & reload verified ledger
            string savedDigest = store.SaveToFile(ledgerPath);
            var reloaded = VehicleConfigurationHistoryStore.LoadAndVerifyFromFile(ledgerPath);
            Assert.Equal(2, reloaded.Revisions.Count);
            Assert.Equal(savedDigest, reloaded.ExportLedger().LedgerDigestSha256);

            // Negative: tampering with ledger file fails closed on reload
            string tampered = File.ReadAllText(ledgerPath).Replace("Payload upgrade", "TAMPERED NOTE");
            File.WriteAllText(ledgerPath, tampered);
            Assert.Throws<InvalidDataException>(() => VehicleConfigurationHistoryStore.LoadAndVerifyFromFile(ledgerPath));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HydF13_03_ExperimentDatasetBuilder_IsOrderInvariant_DeterministicSha256_LeakFree_AndRejectsTampering()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "hyd_f13_03_ds_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string manifestPath = Path.Combine(tempDir, "dataset.manifest.json");

        try
        {
            var archiveDirs = new List<string>();
            for (int i = 1; i <= 10; i++)
            {
                // 5 distinct (Scenario, Vehicle) groups with 2 runs each -> tests group-level leak prevention!
                string scenario = $"scn-{(i + 1) / 2:D2}";
                string vehicle = i % 2 == 0 ? "mavera-01" : "mavera-01";
                string digest = $"prof_digest_{(i % 3) + 1:D2}";
                archiveDirs.Add(CreateSealedRunArchive(
                    tempDir, $"run-{i:D3}", vehicle, "mavera_usv", digest, scenario, seed: (ulong)(1000 + i), frameCount: 4 + i));
            }

            var policy = new DatasetSplitPolicy(
                TrainRatio: 0.60,
                ValidationRatio: 0.20,
                TestRatio: 0.20,
                SplitSeed: 20260901,
                GroupingMode: DatasetSplitGroupingMode.ScenarioAndVehicle);

            // Build in forward order AND reversed order -> SHA-256 and split assignments MUST be identical!
            var dsForward = ExperimentDatasetBuilder.BuildFromArchives(
                "ds-mavera-mc-01", "Mavera Monte Carlo Sweep", archiveDirs, policy, EpochUtc, tempDir);
            var reversedDirs = archiveDirs.AsEnumerable().Reverse().ToList();
            var dsReversed = ExperimentDatasetBuilder.BuildFromArchives(
                "ds-mavera-mc-01", "Mavera Monte Carlo Sweep", reversedDirs, policy, EpochUtc, tempDir);

            Assert.Equal(dsForward.DatasetDigestSha256, dsReversed.DatasetDigestSha256);
            Assert.Equal(dsForward.Runs.Select(r => (r.RunId, r.Split)), dsReversed.Runs.Select(r => (r.RunId, r.Split)));

            // Verify all three splits are populated and strictly leak-free at BOTH RunId and Scenario+Vehicle group level
            Assert.True(dsForward.SplitCounts.TrainRuns > 0);
            Assert.True(dsForward.SplitCounts.ValidationRuns > 0);
            Assert.True(dsForward.SplitCounts.TestRuns > 0);
            Assert.Equal(10, dsForward.SplitCounts.TrainRuns + dsForward.SplitCounts.ValidationRuns + dsForward.SplitCounts.TestRuns);

            var report = ExperimentDatasetBuilder.VerifyDataset(dsForward);
            Assert.True(report.IsValid);
            Assert.True(report.DigestValid);
            Assert.True(report.IsLeakFree);

            var trainGroups = dsForward.GetSplit(DatasetSplitKind.Train).Select(r => r.GroupKey).ToHashSet();
            var valGroups = dsForward.GetSplit(DatasetSplitKind.Validation).Select(r => r.GroupKey).ToHashSet();
            var testGroups = dsForward.GetSplit(DatasetSplitKind.Test).Select(r => r.GroupKey).ToHashSet();
            Assert.Empty(trainGroups.Intersect(valGroups));
            Assert.Empty(trainGroups.Intersect(testGroups));
            Assert.Empty(valGroups.Intersect(testGroups));

            // Save & load verified manifest
            ExperimentDatasetBuilder.SaveManifest(dsForward, manifestPath);
            var loaded = ExperimentDatasetBuilder.LoadAndVerifyManifest(manifestPath);
            Assert.Equal(dsForward.DatasetDigestSha256, loaded.DatasetDigestSha256);

            // Negative 1: tampered dataset manifest fails closed
            File.WriteAllText(manifestPath, File.ReadAllText(manifestPath).Replace("Mavera Monte Carlo Sweep", "TAMPERED"));
            Assert.Throws<InvalidDataException>(() => ExperimentDatasetBuilder.LoadAndVerifyManifest(manifestPath));

            // Negative 2: invalid split ratios (sum != 1.0) rejected
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                ExperimentDatasetBuilder.BuildFromArchives(
                    "ds-bad", "Bad Split", archiveDirs, new DatasetSplitPolicy(0.7, 0.2, 0.2, 1), EpochUtc, tempDir));

            // Negative 3: duplicate run archive rejected
            Assert.Throws<InvalidOperationException>(() =>
                ExperimentDatasetBuilder.BuildFromArchives(
                    "ds-dup", "Dup Run", new[] { archiveDirs[0], archiveDirs[0] }, policy, EpochUtc, tempDir));

            // Negative 4: tampered underlying run archive rejected fail-closed before dataset creation
            string telemetryPath = Path.Combine(archiveDirs[0], RunArchiveManifestV1.TelemetryStreamFileName);
            File.AppendAllText(telemetryPath, "\n{\"tampered\":true}");
            Assert.Throws<InvalidDataException>(() =>
                ExperimentDatasetBuilder.BuildFromArchives(
                    "ds-tampered-run", "Tampered Input", archiveDirs, policy, EpochUtc, tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}

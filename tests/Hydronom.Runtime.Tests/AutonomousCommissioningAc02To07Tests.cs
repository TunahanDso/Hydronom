using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Runtime.Commissioning;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-AC-02..07 — Hardware target catalog, passive device discovery, firmware provisioning &amp;
/// virtual bootloader recovery, bidirectional HydroLink HR/2 capability pages, hardware inventory
/// epistemic separation, and VehicleProfile draft + mission eligibility builder.
/// </summary>
public sealed class AutonomousCommissioningAc02To07Tests
{
    [Fact]
    public void HydAc02_TargetCatalog_ResolvesDistinctSameMcuBoards_AndRejectsIncompleteOrConflictingPinMaps()
    {
        var catalog = HardwareTargetCatalog.CreateDefaultCatalog();

        // Two distinct boards using identical STM32H743 MCU resolve independently by BoardId + Revision
        var devA = catalog.Resolve("ref-stm32h7-dev", "revA");
        var carrierB = catalog.Resolve("ref-stm32h7-carrier", "revB");
        Assert.Equal(TargetResolutionStatus.Resolved, devA.Status);
        Assert.Equal(TargetResolutionStatus.Resolved, carrierB.Status);
        Assert.True(devA.CanGenerateWritePlan);
        Assert.NotEqual(devA.Entry!.BootloaderProtocol, carrierB.Entry!.BootloaderProtocol);

        // Lookup by shared MCU alone MUST be ambiguous and MUST NOT emit a write plan!
        var mcuOnly = catalog.Resolve(null, null, "STM32H743");
        Assert.Equal(TargetResolutionStatus.AmbiguousTarget, mcuOnly.Status);
        Assert.False(mcuOnly.CanGenerateWritePlan);

        // Missing memory map & conflicting pin functions MUST be rejected!
        bool regMissingMem = catalog.TryRegister(new TargetCatalogEntry(
            "bad-board", "rev1", "STM32H743", "DFU", 0, 0, 480_000_000,
            new[] { "i2c" },
            new Dictionary<string, string> { ["PA1"] = "I2C1_SCL", ["PA2"] = "I2C1_SCL" },
            new Dictionary<string, double>(),
            TargetSupportLevel.Experimental, false), out var issues);
        Assert.False(regMissingMem);
        Assert.Contains("MISSING_OR_INVALID_FLASH_MEMORY_MAP", issues);
        Assert.Contains("CONFLICTING_PIN_FUNCTION:I2C1_SCL", issues);
    }

    [Fact]
    public void HydAc03_PassiveDiscovery_DeduplicatesDualPath_FlagsSerialLessTwins_AndNeverGrantsWriteAuthority()
    {
        var catalog = HardwareTargetCatalog.CreateDefaultCatalog();
        var discovery = new PassiveDeviceDiscoveryService(catalog);

        var observations = new[]
        {
            // Same physical board visible over USB and Serial (different OS port paths!)
            new RawEndpointObservation("COM4", EndpointTransportKind.Serial, true, DeviceRuntimeMode.HydRustRunning, "SN-001", "ref-stm32h7-dev", "revA", "digest1"),
            new RawEndpointObservation("/dev/bus/usb/001/005", EndpointTransportKind.Usb, true, DeviceRuntimeMode.HydRustRunning, "SN-001", "ref-stm32h7-dev", "revA", "digest1"),
            // Bootloader mode distinct from running HydRust
            new RawEndpointObservation("USB-DFU-0", EndpointTransportKind.Usb, true, DeviceRuntimeMode.Bootloader, "SN-002", "ref-stm32h7-carrier", "revB", null),
            // Permission denied endpoint
            new RawEndpointObservation("/dev/ttyACM9", EndpointTransportKind.Serial, false, DeviceRuntimeMode.Unknown, null, null, null, null, "EACCES"),
            // Serial-less twin boards (ambiguous!)
            new RawEndpointObservation("COM7", EndpointTransportKind.Serial, true, DeviceRuntimeMode.HydRustRunning, null, "ref-stm32h7-dev", "revA", "digest2"),
            new RawEndpointObservation("COM8", EndpointTransportKind.Serial, true, DeviceRuntimeMode.HydRustRunning, null, "ref-stm32h7-dev", "revA", "digest2"),
        };

        var results = discovery.Discover(observations);

        // Passive scan NEVER grants write authority!
        Assert.All(results, r => Assert.False(r.AutomaticWritePermitted));

        var dedup = results.Single(r => r.HardwareSerial == "SN-001");
        Assert.Equal(DiscoveryMatchStatus.RecognizedMultiPathDeduplicated, dedup.MatchStatus);
        Assert.Equal(2, dedup.ObservedPaths.Count);
        Assert.DoesNotContain("COM4", dedup.StableIdentityKey); // Port name NEVER used as persistent key!

        var boot = results.Single(r => r.HardwareSerial == "SN-002");
        Assert.Equal(DeviceRuntimeMode.Bootloader, boot.Mode);

        Assert.Contains(results, r => r.MatchStatus == DiscoveryMatchStatus.PermissionDenied);
        Assert.Contains(results, r => r.MatchStatus == DiscoveryMatchStatus.AmbiguousTwinWithoutSerial && r.ObservedPaths.Count == 2);
    }

    [Fact]
    public void HydAc04_FirmwarePlannerAndVirtualBootloader_EnforcesSignaturesNoOpDowngradeAndRollbackOnInterruption()
    {
        byte[] key = Encoding.ASCII.GetBytes("HYDRONOM_TRUSTED_FW_SIGNING_KEY!");
        var planner = new FirmwareProvisioningPlanner(key);

        byte[] fwV1Bytes = Encoding.UTF8.GetBytes("hydrust-virtual-image-v1.0.0");
        byte[] fwV2Bytes = Encoding.UTF8.GetBytes("hydrust-virtual-image-v2.0.0");
        string d1 = FirmwareProvisioningPlanner.ComputeDigest(fwV1Bytes);
        string d2 = FirmwareProvisioningPlanner.ComputeDigest(fwV2Bytes);

        var pkgV1 = new FirmwarePackageDescriptor("pkg-v1", "virtual-hydrust-sil", "v1", new Version(1, 0, 0), 2, fwV1Bytes, d1, planner.SignPayload(fwV1Bytes));
        var pkgV2 = new FirmwarePackageDescriptor("pkg-v2", "virtual-hydrust-sil", "v1", new Version(2, 0, 0), 2, fwV2Bytes, d2, planner.SignPayload(fwV2Bytes));

        var targetOnV2 = new InstalledTargetFirmwareState("virtual-hydrust-sil", "v1", new Version(2, 0, 0), d2, 2, HasVerifiedRecoveryPath: true, ConfigBackupCaptured: true);
        var targetOnV1 = new InstalledTargetFirmwareState("virtual-hydrust-sil", "v1", new Version(1, 0, 0), d1, 2, HasVerifiedRecoveryPath: true, ConfigBackupCaptured: false);
        var targetNoRecovery = targetOnV1 with { HasVerifiedRecoveryPath = false };

        // Same version -> NoOp
        Assert.Equal(FirmwarePlanAction.NoOpAlreadyCurrent, planner.CreatePlan(targetOnV2, pkgV2).Action);

        // Unauthorized downgrade -> Rejected
        Assert.Equal(FirmwarePlanAction.RejectedUnauthorizedDowngrade, planner.CreatePlan(targetOnV2, pkgV1).Action);

        // Tampered signature -> Rejected
        Assert.Equal(FirmwarePlanAction.RejectedInvalidSignature,
            planner.CreatePlan(targetOnV1, pkgV2 with { SignatureHex = "0000" }).Action);

        // Wrong board revision -> Rejected
        Assert.Equal(FirmwarePlanAction.RejectedIncompatibleTarget,
            planner.CreatePlan(targetOnV1, pkgV2 with { BoardRevision = "v9" }).Action);

        // Unattended without recovery path -> Rejected
        Assert.Equal(FirmwarePlanAction.RejectedNoRecoveryPathForUnattended,
            planner.CreatePlan(targetNoRecovery, pkgV2, unattendedExecution: true).Action);

        // Valid upgrade plan -> test virtual bootloader interruption, corrupt wire, and clean install!
        var validPlan = planner.CreatePlan(targetOnV1, pkgV2);
        Assert.Equal(FirmwarePlanAction.ReadyToInstall, validPlan.Action);
        Assert.True(validPlan.RequiresBackupBeforeWrite);

        var vboot = new VirtualBootloaderExecutor(d1);

        var interrupted = vboot.ExecutePlan(validPlan, fwV2Bytes, injectMidWriteInterruption: true);
        Assert.False(interrupted.Succeeded);
        Assert.True(interrupted.RolledBackToBackup);
        Assert.True(interrupted.ReconnectedVerified);
        Assert.Equal(d1, vboot.ActiveDigestSha256);

        var corruptWire = vboot.ExecutePlan(validPlan, fwV2Bytes, injectCorruptWireBytes: true);
        Assert.False(corruptWire.Succeeded);
        Assert.True(corruptWire.RolledBackToBackup);
        Assert.Equal(d1, vboot.ActiveDigestSha256);

        var clean = vboot.ExecutePlan(validPlan, fwV2Bytes);
        Assert.True(clean.Succeeded);
        Assert.True(clean.ReconnectedVerified);
        Assert.Equal(d2, vboot.ActiveDigestSha256);
    }

    [Fact]
    public void HydAc05_HydroLinkCapabilityPage_GoldenVectorRoundtrip_OutOfOrder_Duplicate_AndLegacyPeerIsolation()
    {
        var e0 = new HydroLinkCapabilityComponentEntryV2(101, 1, 1, EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Healthy, 2, 0x3F, 1000, 0x03, 0x01, 0);
        var e1 = new HydroLinkCapabilityComponentEntryV2(201, 2, 5, EvidenceProvenanceKind.HardwareReported, ComponentHealthCodeV1.Unknown, 4, 0x00, 500, 0x04, 0x02, 0);

        var page0 = new HydroLinkCapabilityPageV2(1, 0, 2, 0x000FUL, 0x0005UL, new[] { e0 });
        var page1 = new HydroLinkCapabilityPageV2(1, 1, 2, 0x000FUL, 0x0005UL, new[] { e1 });

        byte[] wire = new byte[HydroLinkCapabilityPageV2.MaxWireLength];
        int len = page0.Encode(wire);
        Assert.Equal(40, len);
        Assert.True(HydroLinkCapabilityPageV2.TryDecode(wire.AsSpan(0, len), out var decoded));
        Assert.Equal(page0.PageIndex, decoded!.PageIndex);
        Assert.Equal(e0, decoded.Entries[0]);

        var assembler = new HydroLinkCapabilityPageAssemblerV2();
        // Out-of-order: page1 arrives first -> NOT ready!
        Assert.Equal(CapabilityPageIngestResult.AcceptedIncomplete, assembler.Ingest(page1));
        Assert.False(assembler.IsComplete);
        Assert.Equal(0UL, assembler.ReadyFeaturesForPeer(0xFFFFUL));

        // Duplicate ignored
        Assert.Equal(CapabilityPageIngestResult.DuplicateIgnored, assembler.Ingest(page1));

        // Page0 completes -> legacy peer restricted to known feature mask!
        Assert.Equal(CapabilityPageIngestResult.AcceptedComplete, assembler.Ingest(decoded));
        Assert.True(assembler.IsComplete);
        Assert.Equal(0x0001UL, assembler.ReadyFeaturesForPeer(0x0001UL));
        Assert.Equal(0x0005UL, assembler.ReadyFeaturesForPeer(0x000FUL));

        // Invalid: ready bit outside supported mask rejected
        Assert.Equal(CapabilityPageIngestResult.RejectedInvalidPage,
            assembler.Ingest(page0 with { ReadyFeaturesMask = 0x0010UL }));
    }

    [Fact]
    public void HydAc06_And_Ac07_InventoryAndProfileDraftBuilder_PreserveUnknownsAsNull_AndScopeMissionEligibility()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var inv = new HardwareInventoryService();

        // Identified IMU #1 with known mounting, IMU #2 with UNKNOWN mounting (dual IMU prompt!)
        inv.RecordProbe(new HardwareProbeObservation("imu_primary", "Imu", "I2C1", "0x28", "rad/s", false, true, "BNO085-A", false, now, "imu_link", new(0, 0, 0.02), new(1, 0, 0)));
        inv.RecordProbe(new HardwareProbeObservation("imu_backup", "Imu", "I2C1", "0x29", "rad/s", false, true, "BNO085-B", false, now, "imu2_link", null, null));

        // Silent depth sensor -> Unknown + NoResponse (NEVER confirmed absent!)
        var silent = inv.RecordProbe(new HardwareProbeObservation("depth_1", "DepthSensor", "I2C1", "0x76", "m", false, false, null, false, now));
        Assert.Equal(EvidenceProvenanceKind.Unknown, silent.Provenance);
        Assert.Equal(ComponentHealthCodeV1.NoResponse, silent.Health);

        // PWM channel without observed motion -> UnverifiedChannelOnly (NOT confirmed motor!)
        var pwmUnverified = inv.RecordProbe(new HardwareProbeObservation("pwm_aux", "Thruster", "PWM", "CH3", "N", true, true, null, false, now));
        Assert.Equal(MotorPresenceEvidenceV1.UnverifiedChannelOnly, pwmUnverified.MotorEvidence);

        // Verified port thruster with mounting & yaw lever arm
        var verifiedThruster = inv.RecordProbe(new HardwareProbeObservation("port_thruster", "Thruster", "PWM", "CH1", "N", true, true, null, true, now, "thr_port", new(-0.5, 0.3, 0.0), new(1, 0, 0)));
        Assert.Equal(MotorPresenceEvidenceV1.ConfirmedByCurrentOrMotion, verifiedThruster.MotorEvidence);

        // Address collision detected cleanly
        var collided = inv.RecordProbe(new HardwareProbeObservation("rogue_sensor", "Imu", "I2C1", "0x28", "rad/s", false, true, "ROGUE", false, now));
        Assert.Equal(ComponentHealthCodeV1.Faulted, collided.Health);
        Assert.Contains("BUS_ADDRESS_COLLISION", collided.UnknownReason);

        var draft = new VehicleProfileDraftBuilder().BuildDraft("test-usv-01", "draft_usv_01", inv.Snapshot());

        // Unknown mounting stays strictly NULL (never defaulted to 0,0,0!)
        var imu2Draft = draft.Components.Single(c => c.ComponentId == "imu_backup");
        Assert.Null(imu2Draft.MountingPositionM);
        Assert.Null(imu2Draft.MountingAxisDirection);
        Assert.Equal(EvidenceProvenanceKind.Unknown, imu2Draft.GeometryProvenance);

        // Minimal user prompts include dual-IMU disambiguation & unverified PWM channel
        Assert.Contains(draft.RequiredUserPrompts, p => p.MissingField == "PrimaryImuId");
        Assert.Contains(draft.RequiredUserPrompts, p => p.ComponentId == "pwm_aux" && p.MissingField == "MotorAttachment");

        // Missing GNSS blocks ONLY GlobalWaypoint; HeadingHold & AttitudeStabilize stay eligible!
        Assert.True(draft.MissionEligibility.Single(m => m.MissionObjective == "AttitudeStabilize").Eligible);
        Assert.True(draft.MissionEligibility.Single(m => m.MissionObjective == "HeadingHold").Eligible);
        Assert.False(draft.MissionEligibility.Single(m => m.MissionObjective == "GlobalWaypoint").Eligible);
        Assert.False(draft.ReadyForStrictProfileMaterialization);
    }
}

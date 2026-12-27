using Hydronom.Core.Control;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Vehicles.Loading;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-B04 verification suite:
/// - Separates Capability, DigitalTwin (Simulation), and DeviceBinding views from profile version + SHA-256 digest.
/// - Simulation (DigitalTwinView) needs zero hardware pin/channel information (works even with empty or symbolic labels).
/// - Physical DeviceBindingView strictly rejects ambiguous labels (e.g. "pwm_left"), empty labels, duplicate channels,
///   and unsupported schema versions; digest change invalidates prior device mapping.
/// - Config overrides preserve explicit source provenance.
/// </summary>
public sealed class VehicleProfileViewsRuntimeTests
{
    [Fact]
    public void ThreeViews_SeparateCapabilityDigitalTwinAndDeviceBinding_WithDeterministicDigest()
    {
        var loader = new VehicleProfilePackageLoader();
        var uuv = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));

        var overrides = new[]
        {
            new ConfigOverrideRecord(
                Key: "Runtime:TelemetrySummary:StateAuthority:MinConfidence",
                Source: "Configs/runtime.json",
                ProfileValue: null,
                EffectiveValue: "0.45")
        };

        var cap = VehicleProfileViewProjector.ProjectCapabilityView(uuv, overrides);
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(uuv, overrides);
        var device = VehicleProfileViewProjector.ProjectDeviceBindingView(uuv);

        // Same version & deterministic SHA-256 digest across all three views.
        Assert.StartsWith("hydronom.vehicle-profile.v1@1.", cap.SchemaVersion, StringComparison.Ordinal);
        Assert.Equal(cap.ProfileDigest, twin.ProfileDigest);
        Assert.Equal(cap.ProfileDigest, device.ProfileDigest);
        Assert.Equal(64, cap.ProfileDigest.Length);

        // Capability view reflects GPS-less UUV: DepthHold/HeadingHold supported, GlobalWaypoint NOT supported.
        Assert.True(cap.CanGenerateVerticalForce);
        Assert.Contains(MissionObjectiveKind.DepthHold, cap.SupportedObjectives);
        Assert.Contains(MissionObjectiveKind.HeadingHold, cap.SupportedObjectives);
        Assert.DoesNotContain(MissionObjectiveKind.GlobalWaypoint, cap.SupportedObjectives);
        Assert.Single(cap.ConfigOverrides);
        Assert.Equal("Configs/runtime.json", cap.ConfigOverrides[0].Source);

        // DigitalTwin view holds 6 logical thrusters with physics & geometry, zero pin numbers.
        Assert.Equal(13.5, twin.MassKg);
        Assert.Equal(6, twin.LogicalThrusters.Count);
        Assert.Equal("thruster_surge_left", twin.LogicalThrusters[0].LogicalId);

        // DeviceBinding view maps pwm_1..pwm_6 to explicit channels 1..6.
        Assert.Equal(6, device.ActuatorBindings.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, device.ActuatorBindings.Select(b => b.PhysicalChannelIndex).ToArray());
        Assert.True(device.MatchesSessionDigest(cap.ProfileDigest));
    }

    [Fact]
    public void DigitalTwinView_NeedsZeroPinInformation_WhilePhysicalDeviceViewRejectsAmbiguousChannelLabels()
    {
        var loader = new VehicleProfilePackageLoader();
        var surface = loader.LoadProfile(FindProfileDir("hydronom_surface_mk1"));

        // hydronom_surface_mk1 uses symbolic labels "pwm_left" / "pwm_right".
        // DigitalTwinView MUST succeed without needing physical pin numbers (even if Channel is empty!).
        var pinlessSurface = surface with
        {
            Actuation = surface.Actuation with
            {
                Thrusters = surface.Actuation.Thrusters.Select(t => t with { Channel = "" }).ToArray()
            }
        };

        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(pinlessSurface);
        Assert.Equal(2, twin.LogicalThrusters.Count);
        Assert.Equal(12.0, twin.MassKg);

        // Negative counter-example 1: ambiguous label "pwm_left" MUST be rejected on physical DeviceBindingView!
        var ambiguousEx = Assert.Throws<InvalidOperationException>(() =>
            VehicleProfileViewProjector.ProjectDeviceBindingView(surface));
        Assert.Contains("AMBIGUOUS_CHANNEL_LABEL", ambiguousEx.Message, StringComparison.Ordinal);

        // Negative counter-example 2: empty channel MUST be rejected on physical DeviceBindingView!
        var emptyEx = Assert.Throws<InvalidOperationException>(() =>
            VehicleProfileViewProjector.ProjectDeviceBindingView(pinlessSurface));
        Assert.Contains("AMBIGUOUS_CHANNEL_LABEL", emptyEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceBindingView_RejectsDuplicatePhysicalChannels_AndUnsupportedSchemaVersion_AndDigestMismatch()
    {
        var loader = new VehicleProfilePackageLoader();
        var uuv = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));

        // Negative counter-example 3: duplicate physical channel (pwm_1 and ch_1 both resolve to channel 1)
        var duplicateChannel = uuv with
        {
            Actuation = uuv.Actuation with
            {
                Thrusters = new[]
                {
                    uuv.Actuation.Thrusters[0] with { Id = "t_a", Channel = "pwm_1" },
                    uuv.Actuation.Thrusters[1] with { Id = "t_b", Channel = "ch_1" }
                }
            }
        };
        var dupEx = Assert.Throws<InvalidOperationException>(() =>
            VehicleProfileViewProjector.ProjectDeviceBindingView(duplicateChannel));
        Assert.Contains("DUPLICATE_PHYSICAL_CHANNEL", dupEx.Message, StringComparison.Ordinal);

        // Negative counter-example 4: unsupported schema/version rejected across all 3 views
        var badVersion = uuv with
        {
            Manifest = uuv.Manifest with { Version = "9.0.0" }
        };
        Assert.Contains("UNSUPPORTED_PROFILE_SCHEMA_VERSION",
            Assert.Throws<InvalidOperationException>(() => VehicleProfileViewProjector.ProjectCapabilityView(badVersion)).Message,
            StringComparison.Ordinal);
        Assert.Contains("UNSUPPORTED_PROFILE_SCHEMA_VERSION",
            Assert.Throws<InvalidOperationException>(() => VehicleProfileViewProjector.ProjectDigitalTwinView(badVersion)).Message,
            StringComparison.Ordinal);
        Assert.Contains("UNSUPPORTED_PROFILE_SCHEMA_VERSION",
            Assert.Throws<InvalidOperationException>(() => VehicleProfileViewProjector.ProjectDeviceBindingView(badVersion)).Message,
            StringComparison.Ordinal);

        var badSchema = uuv with
        {
            Manifest = uuv.Manifest with { Schema = "hydronom.vehicle-profile.v9" }
        };
        var badSchemaEx = Assert.Throws<VehicleProfileValidationException>(() =>
            VehicleProfileViewProjector.ProjectDigitalTwinView(badSchema));
        Assert.Contains("manifest.schema", badSchemaEx.Message, StringComparison.Ordinal);

        // Digest diff & invalidation when profile mass or channel changes
        var modifiedMass = uuv with
        {
            Physical = uuv.Physical with
            {
                Mass = uuv.Physical.Mass with { MassKg = 14.2 }
            }
        };

        var diff = VehicleProfileViewProjector.Diff(uuv, modifiedMass);
        Assert.True(diff.DigestChanged);
        Assert.True(diff.DigitalTwinChanged);
        Assert.False(diff.DeviceBindingChanged);
        Assert.True(diff.InvalidatesActiveDeviceBinding);
        Assert.Contains("DigitalTwinView", diff.ChangedSections);

        var oldDeviceView = VehicleProfileViewProjector.ProjectDeviceBindingView(uuv);
        var mismatchEx = Assert.Throws<InvalidOperationException>(() =>
            oldDeviceView.EnsureDigestMatches(diff.AfterDigest));
        Assert.Contains("PROFILE_DIGEST_MISMATCH", mismatchEx.Message, StringComparison.Ordinal);
    }

    private static string FindProfileDir(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", profileId);
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }
}

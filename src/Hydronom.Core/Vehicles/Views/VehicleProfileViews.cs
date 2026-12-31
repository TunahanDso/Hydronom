using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Core.Vehicles.Views
{
    public sealed record ConfigOverrideRecord(
        string Key,
        string Source,
        string? ProfileValue,
        string EffectiveValue);

    public sealed record DigitalTwinThrusterSpec(
        string LogicalId,
        string Name,
        Vec3 PositionM,
        Vec3 Direction,
        double MaxForwardThrustN,
        double MaxReverseThrustN,
        bool CanReverse)
    {
        /// <summary>Moment about the thrust axis per Newton from the spin of the rotor. 0 when the profile does not model it.</summary>
        public double ReactionTorquePerNewtonM { get; init; }
    }

    public sealed record PhysicalActuatorChannelBinding(
        string LogicalActuatorId,
        int PhysicalChannelIndex,
        string RawChannelLabel,
        double MaxForwardThrustN,
        double MaxReverseThrustN,
        bool CanReverse);

    /// <summary>
    /// View 1 — Capability View: read by mission/planner/control layers.
    /// Carries motion freedoms, observable sensor kinds, supported objectives, and operational limits.
    /// Contains zero hardware pin/channel details.
    /// </summary>
    public sealed record VehicleCapabilityView(
        string ProfileId,
        string VehicleId,
        string SchemaVersion,
        string ProfileDigest,
        VehicleCapabilityProfile CapabilityProfile,
        bool CanGenerateVerticalForce,
        IReadOnlyList<VehicleSensorKind> ObservableSensorKinds,
        IReadOnlyList<MissionObjectiveKind> SupportedObjectives,
        VehicleOperationalLimits OperationalLimits,
        IReadOnlyList<ConfigOverrideRecord> ConfigOverrides);

    /// <summary>
    /// View 2 — Digital Twin / Simulation View: read by physics and virtual sensor simulators.
    /// Requires zero hardware pin/channel numbers (thrusters are addressed purely by logical ID and geometry).
    /// </summary>
    public sealed record VehicleDigitalTwinView(
        string ProfileId,
        string VehicleId,
        string SchemaVersion,
        string ProfileDigest,
        double MassKg,
        Vec3 CenterOfMassM,
        Vec3 InertiaKgM2,
        VehicleBuoyancyProfile Buoyancy,
        VehicleHydrodynamicProfile Hydrodynamics,
        VehicleSimulationProfile Simulation,
        IReadOnlyList<DigitalTwinThrusterSpec> LogicalThrusters,
        IReadOnlyList<VehicleSensorMount> SensorMounts,
        IReadOnlyList<ConfigOverrideRecord> ConfigOverrides);

    /// <summary>
    /// View 3 — Physical Device Binding View: belongs exclusively to HydRust / physical device mapping.
    /// Forbids silent numeric channel derivation from array order or ambiguous labels and binds strictly to ProfileDigest.
    /// </summary>
    public sealed record VehicleDeviceBindingView(
        string ProfileId,
        string VehicleId,
        string SchemaVersion,
        string ProfileDigest,
        IReadOnlyList<PhysicalActuatorChannelBinding> ActuatorBindings)
    {
        public bool MatchesSessionDigest(string? activeSessionDigest) =>
            !string.IsNullOrWhiteSpace(activeSessionDigest) &&
            string.Equals(ProfileDigest, activeSessionDigest.Trim(), StringComparison.OrdinalIgnoreCase);

        public void EnsureDigestMatches(string? activeSessionDigest)
        {
            if (!MatchesSessionDigest(activeSessionDigest))
            {
                throw new InvalidOperationException(
                    $"PROFILE_DIGEST_MISMATCH: Device binding for '{ProfileId}' expects digest '{ProfileDigest}', " +
                    $"but session carries '{activeSessionDigest ?? "<none>"}'. Previous device mapping is invalidated.");
            }
        }
    }

    public sealed record VehicleProfileViewDiff(
        string BeforeDigest,
        string AfterDigest,
        bool DigestChanged,
        bool CapabilityChanged,
        bool DigitalTwinChanged,
        bool DeviceBindingChanged,
        bool InvalidatesActiveDeviceBinding,
        IReadOnlyList<string> ChangedSections);

    /// <summary>
    /// Projects a validated VehicleProfile into three strictly separated views (HYD-B04 / Master V2 §03):
    /// 1) VehicleCapabilityView (planner/mission)
    /// 2) VehicleDigitalTwinView (simulation — zero hardware pin dependency)
    /// 3) VehicleDeviceBindingView (physical device mapping — strict explicit channels, zero silent fallback)
    /// </summary>
    public static class VehicleProfileViewProjector
    {
        public const string SupportedManifestSchema = "hydronom.vehicle-profile.v1";

        private static readonly Regex SupportedVersionRegex =
            new(@"^1\.\d+(\.\d+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ExplicitChannelRegex =
            new(@"^(?:[A-Za-z][A-Za-z0-9_-]*[:_-])?(\d+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public static string ComputeDigest(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);

            var canonicalJson = JsonSerializer.Serialize(profile, CanonicalJsonOptions);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static string ValidateSchemaVersion(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            var schema = profile.Manifest?.Schema?.Trim();
            if (!string.Equals(schema, SupportedManifestSchema, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"UNSUPPORTED_PROFILE_SCHEMA_VERSION: Profile '{profile.ProfileId}' declares schema '{schema ?? "<missing>"}'. Expected '{SupportedManifestSchema}'.");
            }

            var version = profile.Manifest?.Version?.Trim();
            if (string.IsNullOrWhiteSpace(version) || !SupportedVersionRegex.IsMatch(version))
            {
                throw new InvalidOperationException(
                    $"UNSUPPORTED_PROFILE_SCHEMA_VERSION: Profile '{profile.ProfileId}' declares version '{version ?? "<missing>"}'. Expected major version 1.x.");
            }

            return $"{schema}@{version}";
        }

        public static VehicleCapabilityView ProjectCapabilityView(
            VehicleProfile profile,
            IReadOnlyList<ConfigOverrideRecord>? configOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);
            var schemaVersion = ValidateSchemaVersion(profile);
            var digest = ComputeDigest(profile);

            var capability = VehicleCapabilityProfileFactory.FromVehicleProfile(profile).Sanitized();
            var canGenerateVertical =
                profile.Actuation.Enabled &&
                profile.Actuation.ActiveThrusters.Any(t =>
                    Math.Abs(t.Direction.Z) > 1e-3 && t.MaxForwardThrustN > 0.0);

            var sensorKinds = profile.Sensors.Enabled
                ? profile.Sensors.ActiveSensors.Select(s => s.Kind).Distinct().OrderBy(k => k).ToArray()
                : Array.Empty<VehicleSensorKind>();

            var supportedObjectives = new List<MissionObjectiveKind>();
            var hasImu = profile.Sensors.Enabled && profile.Sensors.HasImu;
            var hasGps = profile.Sensors.Enabled && profile.Sensors.HasGps;
            var hasDepth = profile.Sensors.Enabled && profile.Sensors.HasDepthSensor;
            var hasSurge = capability.PositiveSurgeAuthority > 1e-6;
            var hasYaw = capability.CanGenerateYawMoment;

            if (hasImu && hasYaw)
                supportedObjectives.Add(MissionObjectiveKind.HeadingHold);
            if (hasImu)
                supportedObjectives.Add(MissionObjectiveKind.AttitudeStabilize);
            if (hasDepth && hasImu && canGenerateVertical && hasYaw)
                supportedObjectives.Add(MissionObjectiveKind.DepthHold);
            if (hasGps && hasImu && hasSurge && hasYaw)
            {
                supportedObjectives.Add(MissionObjectiveKind.HoldStation);
                supportedObjectives.Add(MissionObjectiveKind.GlobalWaypoint);
            }
            if (hasGps && hasDepth && hasImu && hasSurge && canGenerateVertical && hasYaw)
                supportedObjectives.Add(MissionObjectiveKind.ThreeDimensionalWaypoint);

            return new VehicleCapabilityView(
                ProfileId: profile.ProfileId.Trim(),
                VehicleId: profile.VehicleId.Trim(),
                SchemaVersion: schemaVersion,
                ProfileDigest: digest,
                CapabilityProfile: capability,
                CanGenerateVerticalForce: canGenerateVertical,
                ObservableSensorKinds: sensorKinds,
                SupportedObjectives: supportedObjectives,
                OperationalLimits: profile.Safety.OperationalLimits,
                ConfigOverrides: NormalizeOverrides(configOverrides));
        }

        public static VehicleDigitalTwinView ProjectDigitalTwinView(
            VehicleProfile profile,
            IReadOnlyList<ConfigOverrideRecord>? configOverrides = null)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);
            var schemaVersion = ValidateSchemaVersion(profile);
            var digest = ComputeDigest(profile);

            var logicalThrusters = profile.Actuation.Enabled
                ? profile.Actuation.ActiveThrusters
                    .Select(t => new DigitalTwinThrusterSpec(
                        LogicalId: t.Id.Trim(),
                        Name: t.Name.Trim(),
                        PositionM: t.PositionM,
                        Direction: t.Direction,
                        MaxForwardThrustN: t.MaxForwardThrustN,
                        MaxReverseThrustN: t.CanReverse ? t.MaxReverseThrustN : 0.0,
                        CanReverse: t.CanReverse && t.MaxReverseThrustN > 0.0)
                    { ReactionTorquePerNewtonM = t.ReactionTorquePerNewtonM })
                    .ToArray()
                : Array.Empty<DigitalTwinThrusterSpec>();

            var sensorMounts = profile.Sensors.Enabled
                ? profile.Sensors.ActiveSensors.ToArray()
                : Array.Empty<VehicleSensorMount>();

            return new VehicleDigitalTwinView(
                ProfileId: profile.ProfileId.Trim(),
                VehicleId: profile.VehicleId.Trim(),
                SchemaVersion: schemaVersion,
                ProfileDigest: digest,
                MassKg: profile.Physical.Mass.MassKg,
                CenterOfMassM: profile.Physical.Mass.CenterOfMassM,
                InertiaKgM2: profile.Physical.Mass.InertiaKgM2,
                Buoyancy: profile.Physical.Buoyancy,
                Hydrodynamics: profile.Physical.Hydrodynamics,
                Simulation: profile.Simulation,
                LogicalThrusters: logicalThrusters,
                SensorMounts: sensorMounts,
                ConfigOverrides: NormalizeOverrides(configOverrides));
        }

        public static VehicleDeviceBindingView ProjectDeviceBindingView(VehicleProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            VehicleProfileValidator.ValidateAndThrow(profile);
            var schemaVersion = ValidateSchemaVersion(profile);
            var digest = ComputeDigest(profile);

            if (!profile.Actuation.Enabled)
            {
                return new VehicleDeviceBindingView(
                    ProfileId: profile.ProfileId.Trim(),
                    VehicleId: profile.VehicleId.Trim(),
                    SchemaVersion: schemaVersion,
                    ProfileDigest: digest,
                    ActuatorBindings: Array.Empty<PhysicalActuatorChannelBinding>());
            }

            var usedChannels = new HashSet<int>();
            var usedLogicalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var bindings = new List<PhysicalActuatorChannelBinding>();

            foreach (var thruster in profile.Actuation.ActiveThrusters)
            {
                var logicalId = thruster.Id.Trim();
                if (!usedLogicalIds.Add(logicalId))
                {
                    throw new InvalidOperationException(
                        $"DUPLICATE_LOGICAL_ACTUATOR_ID: Profile '{profile.ProfileId}' defines duplicate actuator id '{logicalId}'.");
                }

                var channelIndex = ParseStrictPhysicalChannel(profile.ProfileId, logicalId, thruster.Channel);

                if (!usedChannels.Add(channelIndex))
                {
                    throw new InvalidOperationException(
                        $"DUPLICATE_PHYSICAL_CHANNEL: Profile '{profile.ProfileId}' maps multiple actuators to physical channel {channelIndex} (actuator '{logicalId}', label '{thruster.Channel}').");
                }

                bindings.Add(new PhysicalActuatorChannelBinding(
                    LogicalActuatorId: logicalId,
                    PhysicalChannelIndex: channelIndex,
                    RawChannelLabel: thruster.Channel.Trim(),
                    MaxForwardThrustN: thruster.MaxForwardThrustN,
                    MaxReverseThrustN: thruster.CanReverse ? thruster.MaxReverseThrustN : 0.0,
                    CanReverse: thruster.CanReverse && thruster.MaxReverseThrustN > 0.0));
            }

            return new VehicleDeviceBindingView(
                ProfileId: profile.ProfileId.Trim(),
                VehicleId: profile.VehicleId.Trim(),
                SchemaVersion: schemaVersion,
                ProfileDigest: digest,
                ActuatorBindings: bindings);
        }

        public static VehicleProfileViewDiff Diff(VehicleProfile before, VehicleProfile after)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);

            var beforeCap = ProjectCapabilityView(before);
            var afterCap = ProjectCapabilityView(after);
            var beforeTwin = ProjectDigitalTwinView(before);
            var afterTwin = ProjectDigitalTwinView(after);

            var capJsonBefore = JsonSerializer.Serialize(beforeCap with { ProfileDigest = string.Empty }, CanonicalJsonOptions);
            var capJsonAfter = JsonSerializer.Serialize(afterCap with { ProfileDigest = string.Empty }, CanonicalJsonOptions);
            var twinJsonBefore = JsonSerializer.Serialize(beforeTwin with { ProfileDigest = string.Empty }, CanonicalJsonOptions);
            var twinJsonAfter = JsonSerializer.Serialize(afterTwin with { ProfileDigest = string.Empty }, CanonicalJsonOptions);

            var devJsonBefore = JsonSerializer.Serialize(
                before.Actuation.ActiveThrusters.Select(t => new { t.Id, t.Channel, t.MaxForwardThrustN, t.MaxReverseThrustN, t.CanReverse }),
                CanonicalJsonOptions);
            var devJsonAfter = JsonSerializer.Serialize(
                after.Actuation.ActiveThrusters.Select(t => new { t.Id, t.Channel, t.MaxForwardThrustN, t.MaxReverseThrustN, t.CanReverse }),
                CanonicalJsonOptions);

            var digestChanged = !string.Equals(beforeCap.ProfileDigest, afterCap.ProfileDigest, StringComparison.Ordinal);
            var capChanged = !string.Equals(capJsonBefore, capJsonAfter, StringComparison.Ordinal);
            var twinChanged = !string.Equals(twinJsonBefore, twinJsonAfter, StringComparison.Ordinal);
            var devChanged = !string.Equals(devJsonBefore, devJsonAfter, StringComparison.Ordinal);

            var changedSections = new List<string>();
            if (capChanged) changedSections.Add("CapabilityView");
            if (twinChanged) changedSections.Add("DigitalTwinView");
            if (devChanged) changedSections.Add("DeviceBindingView");

            return new VehicleProfileViewDiff(
                BeforeDigest: beforeCap.ProfileDigest,
                AfterDigest: afterCap.ProfileDigest,
                DigestChanged: digestChanged,
                CapabilityChanged: capChanged,
                DigitalTwinChanged: twinChanged,
                DeviceBindingChanged: devChanged,
                InvalidatesActiveDeviceBinding: digestChanged || devChanged,
                ChangedSections: changedSections);
        }

        private static int ParseStrictPhysicalChannel(string profileId, string logicalId, string? rawChannel)
        {
            if (string.IsNullOrWhiteSpace(rawChannel))
            {
                throw new InvalidOperationException(
                    $"AMBIGUOUS_CHANNEL_LABEL: Profile '{profileId}' actuator '{logicalId}' has no physical channel label. Silent numeric channel derivation is forbidden on the physical path.");
            }

            var trimmed = rawChannel.Trim();
            var match = ExplicitChannelRegex.Match(trimmed);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var channelIndex) || channelIndex < 0)
            {
                throw new InvalidOperationException(
                    $"AMBIGUOUS_CHANNEL_LABEL: Profile '{profileId}' actuator '{logicalId}' has non-numeric/ambiguous physical channel label '{trimmed}'. Silent numeric channel derivation is forbidden on the physical path.");
            }

            return channelIndex;
        }

        private static IReadOnlyList<ConfigOverrideRecord> NormalizeOverrides(
            IReadOnlyList<ConfigOverrideRecord>? overrides)
        {
            if (overrides is null || overrides.Count == 0)
                return Array.Empty<ConfigOverrideRecord>();

            foreach (var ov in overrides)
            {
                if (string.IsNullOrWhiteSpace(ov.Key))
                    throw new ArgumentException("ConfigOverrideRecord.Key is required.");
                if (string.IsNullOrWhiteSpace(ov.Source))
                    throw new ArgumentException($"ConfigOverrideRecord for '{ov.Key}' must record its Source.");
            }

            return overrides.ToArray();
        }
    }
}

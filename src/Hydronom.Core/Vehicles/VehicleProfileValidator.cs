using Hydronom.Core.Coordinates;
using Hydronom.Core.Domain;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Core.Vehicles;

/// <summary>
/// Exception thrown when a vehicle profile package fails strict JSON or schema validation.
/// </summary>
public sealed class VehicleProfileValidationException : InvalidOperationException
{
    public string ProfileIdentifier { get; }
    public VehicleProfileValidationResult ValidationResult { get; }

    public VehicleProfileValidationException(
        string profileIdentifier,
        VehicleProfileValidationResult validationResult)
        : base(BuildMessage(profileIdentifier, validationResult))
    {
        ProfileIdentifier = string.IsNullOrWhiteSpace(profileIdentifier) ? "<unknown>" : profileIdentifier.Trim();
        ValidationResult = validationResult ?? throw new ArgumentNullException(nameof(validationResult));
    }

    private static string BuildMessage(string profileIdentifier, VehicleProfileValidationResult result)
    {
        var id = string.IsNullOrWhiteSpace(profileIdentifier) ? "<unknown>" : profileIdentifier.Trim();
        var details = result.Errors.Count > 0
            ? string.Join(" | ", result.Errors)
            : "Unknown validation failure.";
        return $"Vehicle profile '{id}' failed strict schema validation ({result.Errors.Count} error(s)): {details}";
    }
}

/// <summary>
/// Single authoritative, platform-independent strict validator for <see cref="VehicleProfile"/>.
///
/// Design rules:
/// - Does NOT hardcode platform-specific (USV/UUV/UGV/UAV) error branches; platform-specific
///   requirements are validated via capability/safety contracts declared inside the profile itself.
/// - Runs on raw profile data BEFORE sanitization so invalid negative/NaN/missing values are
///   never silently clamped or replaced by defaults.
/// - Every error identifies the profile and the exact offending field path.
/// </summary>
public static class VehicleProfileValidator
{
    public const string SupportedSchema = "hydronom.vehicle-profile.v1";

    private static readonly string[] ConventionTagKeys =
    {
        "coordinateConvention",
        "frameConvention"
    };

    public static VehicleProfileValidationResult Validate(VehicleProfile? profile)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (profile is null)
        {
            errors.Add("[<null>] profile: VehicleProfile instance is null.");
            return VehicleProfileValidationResult.From(errors, warnings);
        }

        string tag = ResolveProfileTag(profile);
        void AddError(string fieldPath, string reason) => errors.Add($"[{tag}] {fieldPath}: {reason}");
        void AddWarning(string fieldPath, string reason) => warnings.Add($"[{tag}] {fieldPath}: {reason}");

        ValidateManifest(profile.Manifest, AddError);
        ValidateIdentity(profile.Identity, profile.Manifest, AddError);
        ValidatePhysical(profile.Physical, AddError, AddWarning);
        ValidateActuation(profile.Actuation, AddError, AddWarning);
        ValidateSensors(profile.Sensors, AddError, AddWarning);
        ValidateSimulation(profile.Simulation, AddError);
        ValidateSafety(profile.Safety, profile.Sensors, AddError, AddWarning);
        ValidateParentChildLink(profile, AddError, AddWarning);

        return VehicleProfileValidationResult.From(errors, warnings);
    }

    public static void ValidateAndThrow(VehicleProfile? profile)
    {
        var result = Validate(profile);
        if (!result.IsValid)
        {
            throw new VehicleProfileValidationException(
                profile is null ? "<null>" : ResolveProfileTag(profile),
                result);
        }
    }

    private static void ValidateManifest(
        VehicleProfileManifest? manifest,
        Action<string, string> addError)
    {
        if (manifest is null)
        {
            addError("manifest", "Manifest section is missing.");
            return;
        }

        if (!string.Equals(manifest.Schema?.Trim(), SupportedSchema, StringComparison.Ordinal))
        {
            addError("manifest.schema", $"Unsupported or missing schema '{manifest.Schema ?? "<null>"}'. Expected '{SupportedSchema}'.");
        }

        if (IsMissingOrPlaceholderId(manifest.ProfileId, "empty", "unknown_vehicle_profile"))
        {
            addError("manifest.profileId", "Manifest profileId is missing or placeholder.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            addError("manifest.name", "Manifest name is required.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Version) ||
            string.Equals(manifest.Version.Trim(), "0.0.0", StringComparison.Ordinal))
        {
            addError("manifest.version", "Manifest version is required and must not be '0.0.0'.");
        }

        if (!Enum.IsDefined(manifest.PlatformKind) || manifest.PlatformKind == VehiclePlatformKind.Unknown)
        {
            addError("manifest.platformKind", $"Manifest platformKind '{manifest.PlatformKind}' is invalid or Unknown.");
        }

        if (manifest.Includes is null)
        {
            addError("manifest.includes", "Manifest includes list cannot be null.");
        }
    }

    private static void ValidateIdentity(
        VehicleIdentityProfile? identity,
        VehicleProfileManifest? manifest,
        Action<string, string> addError)
    {
        if (identity is null)
        {
            addError("identity", "Identity section is missing.");
            return;
        }

        if (IsMissingOrPlaceholderId(identity.ProfileId, "empty", "unknown_vehicle_profile"))
        {
            addError("identity.profileId", "Identity profileId is missing or placeholder.");
        }

        if (IsMissingOrPlaceholderId(identity.VehicleId, "unknown", "unknown-vehicle"))
        {
            addError("identity.vehicleId", "Identity vehicleId is missing or placeholder.");
        }

        if (string.IsNullOrWhiteSpace(identity.DisplayName))
        {
            addError("identity.displayName", "Identity displayName is required.");
        }

        if (!Enum.IsDefined(identity.PlatformKind) || identity.PlatformKind == VehiclePlatformKind.Unknown)
        {
            addError("identity.platformKind", $"Identity platformKind '{identity.PlatformKind}' is invalid or Unknown.");
        }

        if (manifest is not null &&
            !string.IsNullOrWhiteSpace(manifest.ProfileId) &&
            !string.IsNullOrWhiteSpace(identity.ProfileId) &&
            !string.Equals(identity.ProfileId.Trim(), manifest.ProfileId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            addError("identity.profileId", $"ProfileId mismatch: manifest='{manifest.ProfileId}', identity='{identity.ProfileId}'.");
        }

        if (manifest is not null &&
            manifest.PlatformKind != VehiclePlatformKind.Unknown &&
            identity.PlatformKind != VehiclePlatformKind.Unknown &&
            identity.PlatformKind != manifest.PlatformKind)
        {
            addError("identity.platformKind", $"PlatformKind mismatch: manifest='{manifest.PlatformKind}', identity='{identity.PlatformKind}'.");
        }
    }

    private static void ValidatePhysical(
        VehiclePhysicalProfile? physical,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (physical is null)
        {
            addError("physical", "Physical section is missing.");
            return;
        }

        RequirePositiveFinite(physical.LengthM, "physical.lengthM", addError);
        RequirePositiveFinite(physical.WidthM, "physical.widthM", addError);
        RequirePositiveFinite(physical.HeightM, "physical.heightM", addError);
        RequireNonNegativeFinite(physical.CollisionRadiusM, "physical.collisionRadiusM", addError);

        if (physical.Mass is null)
        {
            addError("physical.mass", "Mass properties are missing.");
        }
        else
        {
            RequirePositiveFinite(physical.Mass.MassKg, "physical.mass.massKg", addError);
            RequireFiniteVec(physical.Mass.CenterOfMassM, "physical.mass.centerOfMassM", addError);
            RequirePositiveFiniteVec(physical.Mass.InertiaKgM2, "physical.mass.inertiaKgM2", addError);
        }

        if (physical.Buoyancy is not null)
        {
            RequireFiniteVec(physical.Buoyancy.CenterOfBuoyancyM, "physical.buoyancy.centerOfBuoyancyM", addError);
            RequireFinite(physical.Buoyancy.NeutralBuoyancyErrorKg, "physical.buoyancy.neutralBuoyancyErrorKg", addError);

            if (physical.Buoyancy.Enabled)
            {
                RequirePositiveFinite(physical.Buoyancy.DisplacedVolumeM3, "physical.buoyancy.displacedVolumeM3", addError);
                RequirePositiveFinite(physical.Buoyancy.FluidDensityKgM3, "physical.buoyancy.fluidDensityKgM3", addError);
            }
            else
            {
                RequireNonNegativeFinite(physical.Buoyancy.DisplacedVolumeM3, "physical.buoyancy.displacedVolumeM3", addError);
                RequireNonNegativeFinite(physical.Buoyancy.FluidDensityKgM3, "physical.buoyancy.fluidDensityKgM3", addError);
            }
        }

        if (physical.Hydrodynamics is not null)
        {
            RequireNonNegativeFiniteVec(physical.Hydrodynamics.LinearDrag, "physical.hydrodynamics.linearDrag", addError);
            RequireNonNegativeFiniteVec(physical.Hydrodynamics.QuadraticDrag, "physical.hydrodynamics.quadraticDrag", addError);
            RequireNonNegativeFiniteVec(physical.Hydrodynamics.AngularLinearDrag, "physical.hydrodynamics.angularLinearDrag", addError);
            RequireNonNegativeFiniteVec(physical.Hydrodynamics.AngularQuadraticDrag, "physical.hydrodynamics.angularQuadraticDrag", addError);
            RequireNonNegativeFinite(physical.Hydrodynamics.AddedMassSurgeKg, "physical.hydrodynamics.addedMassSurgeKg", addError);
            RequireNonNegativeFinite(physical.Hydrodynamics.AddedMassSwayKg, "physical.hydrodynamics.addedMassSwayKg", addError);
            RequireNonNegativeFinite(physical.Hydrodynamics.AddedMassHeaveKg, "physical.hydrodynamics.addedMassHeaveKg", addError);
        }

        ValidateConventionTags(physical.Tags, "physical.tags", addError, addWarning);
    }

    private static void ValidateActuation(
        VehicleActuationProfile? actuation,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (actuation is null)
        {
            addError("actuation", "Actuation section is missing.");
            return;
        }

        ValidateConventionTags(actuation.Tags, "actuation.tags", addError, addWarning);

        if (actuation.Thrusters is null)
        {
            addError("actuation.thrusters", "Thrusters collection cannot be null.");
            return;
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int activeCount = 0;

        for (int i = 0; i < actuation.Thrusters.Count; i++)
        {
            var thruster = actuation.Thrusters[i];
            var prefix = $"actuation.thrusters[{i}]";

            if (thruster is null)
            {
                addError(prefix, "Thruster entry is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(thruster.Id))
            {
                addError($"{prefix}.id", "Thruster id is required.");
            }
            else
            {
                var trimmedId = thruster.Id.Trim();
                if (!FrameId.TryParse(trimmedId, out _))
                {
                    addError($"{prefix}.id", $"Thruster id '{thruster.Id}' is not a valid coordinate frame identifier.");
                }

                if (!seenIds.Add(trimmedId))
                {
                    addError($"{prefix}.id", $"Duplicate thruster id '{trimmedId}'.");
                }
            }

            if (!Enum.IsDefined(thruster.Kind) || thruster.Kind == VehicleActuatorKind.Unknown)
            {
                addError($"{prefix}.kind", $"Thruster kind '{thruster.Kind}' is invalid or Unknown.");
            }

            RequireFiniteVec(thruster.PositionM, $"{prefix}.positionM", addError);
            RequireFiniteVec(thruster.Direction, $"{prefix}.direction", addError);

            if (IsFiniteVec(thruster.Direction) && thruster.DirectionMagnitude <= 1e-6)
            {
                addError($"{prefix}.direction", $"Thruster '{thruster.Id}' has a zero-length direction vector.");
            }

            bool isNonThrustControlSurface = thruster.Kind is
                VehicleActuatorKind.Rudder or
                VehicleActuatorKind.Servo or
                VehicleActuatorKind.Steering or
                VehicleActuatorKind.LinearActuator or
                VehicleActuatorKind.RoboticJoint;

            if (thruster.IsEnabled && !isNonThrustControlSurface)
            {
                RequirePositiveFinite(thruster.MaxForwardThrustN, $"{prefix}.maxForwardThrustN", addError);
            }
            else
            {
                RequireNonNegativeFinite(thruster.MaxForwardThrustN, $"{prefix}.maxForwardThrustN", addError);
            }

            RequireNonNegativeFinite(thruster.MaxReverseThrustN, $"{prefix}.maxReverseThrustN", addError);

            if (double.IsFinite(thruster.MaxReverseThrustN))
            {
                if (!thruster.CanReverse && thruster.MaxReverseThrustN > 0.0)
                {
                    addError($"{prefix}.maxReverseThrustN", $"Thruster '{thruster.Id}' has canReverse=false but maxReverseThrustN={thruster.MaxReverseThrustN}.");
                }
                else if (thruster.CanReverse && thruster.IsEnabled && thruster.MaxReverseThrustN <= 0.0)
                {
                    addError($"{prefix}.maxReverseThrustN", $"Thruster '{thruster.Id}' has canReverse=true while enabled, so maxReverseThrustN must be strictly positive.");
                }
            }

            ValidateConventionTags(thruster.Tags, $"{prefix}.tags", addError, addWarning);

            if (thruster.IsEnabled)
            {
                activeCount++;
            }
        }

        if (actuation.Enabled && activeCount == 0)
        {
            addWarning("actuation.thrusters", "Actuation is enabled but no active actuator was configured.");
        }
    }

    private static void ValidateSensors(
        VehicleSensorProfile? sensors,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (sensors is null)
        {
            addError("sensors", "Sensors section is missing.");
            return;
        }

        ValidateConventionTags(sensors.Tags, "sensors.tags", addError, addWarning);

        if (sensors.Sensors is null)
        {
            addError("sensors.sensors", "Sensors collection cannot be null.");
            return;
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int activeCount = 0;

        for (int i = 0; i < sensors.Sensors.Count; i++)
        {
            var sensor = sensors.Sensors[i];
            var prefix = $"sensors.sensors[{i}]";

            if (sensor is null)
            {
                addError(prefix, "Sensor mount entry is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(sensor.Id))
            {
                addError($"{prefix}.id", "Sensor id is required.");
            }
            else
            {
                var trimmedId = sensor.Id.Trim();
                if (!FrameId.TryParse(trimmedId, out _))
                {
                    addError($"{prefix}.id", $"Sensor id '{sensor.Id}' is not a valid coordinate frame identifier.");
                }

                if (!seenIds.Add(trimmedId))
                {
                    addError($"{prefix}.id", $"Duplicate sensor id '{trimmedId}'.");
                }
            }

            if (!Enum.IsDefined(sensor.Kind) || sensor.Kind == VehicleSensorKind.Unknown)
            {
                addError($"{prefix}.kind", $"Sensor kind '{sensor.Kind}' is invalid or Unknown.");
            }

            RequireFiniteVec(sensor.PositionM, $"{prefix}.positionM", addError);
            RequireFiniteVec(sensor.RotationDeg, $"{prefix}.rotationDeg", addError);

            if (!double.IsFinite(sensor.FieldOfViewDeg) || sensor.FieldOfViewDeg < 0.0 || sensor.FieldOfViewDeg > 360.0)
            {
                addError($"{prefix}.fieldOfViewDeg", $"FieldOfViewDeg must be finite and within [0, 360], got '{sensor.FieldOfViewDeg}'.");
            }

            RequireNonNegativeFinite(sensor.RangeM, $"{prefix}.rangeM", addError);

            if (sensor.IsEnabled)
            {
                RequirePositiveFinite(sensor.UpdateRateHz, $"{prefix}.updateRateHz", addError);
                activeCount++;
            }
            else
            {
                RequireNonNegativeFinite(sensor.UpdateRateHz, $"{prefix}.updateRateHz", addError);
            }

            ValidateConventionTags(sensor.Tags, $"{prefix}.tags", addError, addWarning);
        }

        if (sensors.Enabled && activeCount == 0)
        {
            addWarning("sensors.sensors", "Sensor profile is enabled but no active sensor was configured.");
        }
    }

    private static void ValidateSimulation(
        VehicleSimulationProfile? simulation,
        Action<string, string> addError)
    {
        if (simulation is null)
        {
            addError("simulation", "Simulation section is missing.");
            return;
        }

        if (!Enum.IsDefined(simulation.Medium) || simulation.Medium == SimMediumKind.Unknown)
        {
            addError("simulation.medium", $"Simulation medium '{simulation.Medium}' is invalid or Unknown.");
        }

        if (string.IsNullOrWhiteSpace(simulation.PhysicsModel) ||
            string.Equals(simulation.PhysicsModel.Trim(), "unknown", StringComparison.OrdinalIgnoreCase))
        {
            addError("simulation.physicsModel", "Simulation physicsModel is required and must not be 'unknown'.");
        }

        if (!double.IsFinite(simulation.DefaultTimeStepSeconds) ||
            simulation.DefaultTimeStepSeconds <= 0.0 ||
            simulation.DefaultTimeStepSeconds > 0.25)
        {
            addError("simulation.defaultTimeStepSeconds", $"DefaultTimeStepSeconds must be finite and within (0, 0.25], got '{simulation.DefaultTimeStepSeconds}'.");
        }

        RequirePositiveFinite(simulation.MaxSimulationSpeedMps, "simulation.maxSimulationSpeedMps", addError);
        RequirePositiveFinite(simulation.MaxSimulationAngularSpeedDegps, "simulation.maxSimulationAngularSpeedDegps", addError);
    }

    private static void ValidateSafety(
        VehicleSafetyProfile? safety,
        VehicleSensorProfile? sensors,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (safety is null)
        {
            addError("safety", "Safety section is missing.");
            return;
        }

        RequirePositiveFinite(safety.CommsLossTimeoutSeconds, "safety.commsLossTimeoutSeconds", addError);

        if (safety.OperationalLimits is null)
        {
            addError("safety.operationalLimits", "OperationalLimits section is missing.");
        }
        else
        {
            var lim = safety.OperationalLimits;
            RequirePositiveFinite(lim.MaxForwardSpeedMps, "safety.operationalLimits.maxForwardSpeedMps", addError);
            RequireNonNegativeFinite(lim.MaxReverseSpeedMps, "safety.operationalLimits.maxReverseSpeedMps", addError);
            RequireNonNegativeFinite(lim.MaxLateralSpeedMps, "safety.operationalLimits.maxLateralSpeedMps", addError);
            RequireNonNegativeFinite(lim.MaxVerticalSpeedMps, "safety.operationalLimits.maxVerticalSpeedMps", addError);
            RequirePositiveFinite(lim.MaxYawRateDegps, "safety.operationalLimits.maxYawRateDegps", addError);

            if (!double.IsFinite(lim.MaxRollDeg) || lim.MaxRollDeg < 0.0 || lim.MaxRollDeg > 180.0)
            {
                addError("safety.operationalLimits.maxRollDeg", $"MaxRollDeg must be finite and within [0, 180], got '{lim.MaxRollDeg}'.");
            }

            if (!double.IsFinite(lim.MaxPitchDeg) || lim.MaxPitchDeg < 0.0 || lim.MaxPitchDeg > 180.0)
            {
                addError("safety.operationalLimits.maxPitchDeg", $"MaxPitchDeg must be finite and within [0, 180], got '{lim.MaxPitchDeg}'.");
            }

            RequireNonNegativeFinite(lim.MinDepthM, "safety.operationalLimits.minDepthM", addError);
            RequireNonNegativeFinite(lim.MaxDepthM, "safety.operationalLimits.maxDepthM", addError);
            if (double.IsFinite(lim.MinDepthM) && double.IsFinite(lim.MaxDepthM) && lim.MaxDepthM < lim.MinDepthM)
            {
                addError("safety.operationalLimits.maxDepthM", $"MaxDepthM ({lim.MaxDepthM}) cannot be less than MinDepthM ({lim.MinDepthM}).");
            }

            RequirePositiveFinite(lim.MaxOperatingTimeSeconds, "safety.operationalLimits.maxOperatingTimeSeconds", addError);

            if (!double.IsFinite(lim.MinBatteryPercent) || lim.MinBatteryPercent < 0.0 || lim.MinBatteryPercent > 100.0)
            {
                addError("safety.operationalLimits.minBatteryPercent", $"MinBatteryPercent must be finite and within [0, 100], got '{lim.MinBatteryPercent}'.");
            }
        }

        // Capability-driven safety contract checks (platform-independent!).
        if (safety.Enabled && sensors is not null)
        {
            if (safety.RequiresDepthSensor && !sensors.HasDepthSensor)
            {
                addError("safety.requiresDepthSensor", "Safety profile declares requiresDepthSensor=true, but no active depth/pressure sensor is configured.");
            }

            if (safety.RequiresLeakSensor && !sensors.HasLeakSensor)
            {
                addError("safety.requiresLeakSensor", "Safety profile declares requiresLeakSensor=true, but no active leak sensor is configured.");
            }

            if (safety.RequiresBatteryMonitor && !sensors.HasAny(VehicleSensorKind.BatteryMonitor))
            {
                addError("safety.requiresBatteryMonitor", "Safety profile declares requiresBatteryMonitor=true, but no active battery monitor sensor is configured.");
            }
        }

        ValidateConventionTags(safety.Tags, "safety.tags", addError, addWarning);
    }

    private static void ValidateParentChildLink(
        VehicleProfile profile,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (profile.ParentChildLink is not { } link || !link.IsLinked)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(link.ParentVehicleId))
        {
            addError("parentChildLink.parentVehicleId", "Linked parent-child profile must specify parentVehicleId.");
        }

        if (!string.IsNullOrWhiteSpace(profile.Identity?.VehicleId) &&
            !string.Equals(link.ChildVehicleId?.Trim(), profile.Identity.VehicleId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            addWarning("parentChildLink.childVehicleId", $"ChildVehicleId '{link.ChildVehicleId}' does not match profile VehicleId '{profile.Identity.VehicleId}'.");
        }
    }

    private static void ValidateConventionTags(
        IReadOnlyDictionary<string, string>? tags,
        string pathPrefix,
        Action<string, string> addError,
        Action<string, string> addWarning)
    {
        if (tags is null)
        {
            return;
        }

        foreach (var (key, rawValue) in tags)
        {
            if (ConventionTagKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)))
            {
                if (!TryParseRightHandedConvention(rawValue, out _))
                {
                    addError($"{pathPrefix}.{key}", $"Invalid or unsupported coordinate convention '{rawValue ?? "<null>"}'. Expected one of: ENU, FLU, NED, FRD, Optical.");
                }
            }
            else if (string.Equals(key, "coordinateFrame", StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrWhiteSpace(rawValue) &&
                     !TryParseRightHandedConvention(rawValue, out _))
            {
                // Keep backwards compatibility with existing descriptive coordinateFrame tags while surfacing a clear warning.
                addWarning($"{pathPrefix}.{key}", $"Legacy descriptive coordinateFrame tag '{rawValue}' is non-canonical; prefer coordinateConvention (ENU/FLU/NED/FRD/Optical).");
            }
        }
    }

    private static bool TryParseRightHandedConvention(string? value, out CoordinateConvention convention)
    {
        convention = CoordinateConvention.Unknown;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out convention) &&
               CoordinateConventionRules.IsDefinedRightHanded(convention);
    }

    private static string ResolveProfileTag(VehicleProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.Identity?.ProfileId))
        {
            return profile.Identity.ProfileId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(profile.Manifest?.ProfileId))
        {
            return profile.Manifest.ProfileId.Trim();
        }

        return "<unknown-profile>";
    }

    private static bool IsMissingOrPlaceholderId(string? value, params string[] placeholders)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        return placeholders.Any(p => string.Equals(trimmed, p, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static void RequireFinite(double value, string fieldPath, Action<string, string> addError)
    {
        if (!double.IsFinite(value))
        {
            addError(fieldPath, $"Value must be finite, got '{value}'.");
        }
    }

    private static void RequirePositiveFinite(double value, string fieldPath, Action<string, string> addError)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            addError(fieldPath, $"Value must be finite and strictly positive, got '{value}'.");
        }
    }

    private static void RequireNonNegativeFinite(double value, string fieldPath, Action<string, string> addError)
    {
        if (!double.IsFinite(value) || value < 0.0)
        {
            addError(fieldPath, $"Value must be finite and non-negative, got '{value}'.");
        }
    }

    private static void RequireFiniteVec(Vec3 value, string fieldPath, Action<string, string> addError)
    {
        if (!IsFiniteVec(value))
        {
            addError(fieldPath, $"Vector must have finite components, got ({value.X}, {value.Y}, {value.Z}).");
        }
    }

    private static void RequirePositiveFiniteVec(Vec3 value, string fieldPath, Action<string, string> addError)
    {
        if (!double.IsFinite(value.X) || value.X <= 0.0 ||
            !double.IsFinite(value.Y) || value.Y <= 0.0 ||
            !double.IsFinite(value.Z) || value.Z <= 0.0)
        {
            addError(fieldPath, $"All vector components must be finite and strictly positive, got ({value.X}, {value.Y}, {value.Z}).");
        }
    }

    private static void RequireNonNegativeFiniteVec(Vec3 value, string fieldPath, Action<string, string> addError)
    {
        if (!double.IsFinite(value.X) || value.X < 0.0 ||
            !double.IsFinite(value.Y) || value.Y < 0.0 ||
            !double.IsFinite(value.Z) || value.Z < 0.0)
        {
            addError(fieldPath, $"All vector components must be finite and non-negative, got ({value.X}, {value.Y}, {value.Z}).");
        }
    }
}

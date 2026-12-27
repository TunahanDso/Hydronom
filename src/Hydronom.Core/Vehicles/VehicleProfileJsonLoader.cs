using System.Text.Json;
using System.Text.Json.Serialization;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Fleet;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Safety;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Core.Vehicles;

/// <summary>
/// Single authoritative JSON package loader and strict schema validation entry point in Core.
/// Shared by Runtime, Studio, Simulation, CLI, and automated tests with zero rule duplication.
/// </summary>
public sealed class VehicleProfileJsonLoader
{
    private readonly JsonSerializerOptions _jsonOptions;

    public VehicleProfileJsonLoader(JsonSerializerOptions? jsonOptions = null)
    {
        _jsonOptions = jsonOptions ?? CreateStrictJsonOptions();
    }

    public static JsonSerializerOptions CreateStrictJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            NumberHandling = JsonNumberHandling.Strict,
            WriteIndented = true
        };

        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public VehicleProfilePackage LoadPackage(string packageDirectory)
    {
        if (string.IsNullOrWhiteSpace(packageDirectory))
            throw new ArgumentException("Vehicle profile package directory is empty.", nameof(packageDirectory));

        var root = Path.GetFullPath(packageDirectory);

        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Vehicle profile package directory was not found: {root}");

        var manifestPath = Path.Combine(root, "manifest.json");

        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Vehicle profile manifest was not found: {manifestPath}", manifestPath);

        var manifestJson = File.ReadAllText(manifestPath);
        var manifest = DeserializeRequiredObject<VehicleProfileManifest>(manifestJson, "manifest.json", root);

        var controlJson = ReadOptional(root, "control.json");
        var communicationJson = ReadOptional(root, "communication.json");
        ValidateAuxiliaryJsonObjectIfPresent(controlJson, "control.json", root);
        ValidateAuxiliaryJsonObjectIfPresent(communicationJson, "communication.json", root);

        return new VehicleProfilePackage(
            RootDirectory: root,
            Manifest: manifest,
            IdentityJson: ReadOptional(root, "identity.json"),
            PhysicalJson: ReadOptional(root, "physical.json"),
            BuoyancyJson: ReadOptional(root, "buoyancy.json"),
            HydrodynamicsJson: ReadOptional(root, "hydrodynamics.json"),
            ActuationJson: ReadOptional(root, "actuation.json"),
            SensorsJson: ReadOptional(root, "sensors.json"),
            ControlJson: controlJson,
            SimulationJson: ReadOptional(root, "simulation.json"),
            CommunicationJson: communicationJson,
            TetherJson: ReadOptional(root, "tether.json"),
            SafetyJson: ReadOptional(root, "safety.json"));
    }

    public VehicleProfile LoadProfile(string packageDirectory)
    {
        var package = LoadPackage(packageDirectory);
        var root = package.RootDirectory;

        var identity = DeserializeRequiredObject<VehicleIdentityProfile>(package.IdentityJson, "identity.json", root);
        var physical = DeserializeRequiredObject<VehiclePhysicalProfile>(package.PhysicalJson, "physical.json", root);

        var buoyancy = package.BuoyancyJson is not null
            ? DeserializeRequiredObject<VehicleBuoyancyProfile>(package.BuoyancyJson, "buoyancy.json", root)
            : physical.Buoyancy;

        var hydrodynamics = package.HydrodynamicsJson is not null
            ? DeserializeRequiredObject<VehicleHydrodynamicProfile>(package.HydrodynamicsJson, "hydrodynamics.json", root)
            : physical.Hydrodynamics;

        physical = physical with
        {
            Buoyancy = buoyancy!,
            Hydrodynamics = hydrodynamics!
        };

        var actuation = DeserializeRequiredObject<VehicleActuationProfile>(package.ActuationJson, "actuation.json", root);
        var sensors = DeserializeRequiredObject<VehicleSensorProfile>(package.SensorsJson, "sensors.json", root);
        var simulation = DeserializeRequiredObject<VehicleSimulationProfile>(package.SimulationJson, "simulation.json", root);
        var safety = DeserializeRequiredObject<VehicleSafetyProfile>(package.SafetyJson, "safety.json", root);

        var fleetJson = ReadOptional(root, "fleet.json");
        var fleetRole = fleetJson is not null
            ? DeserializeRequiredObject<VehicleFleetRoleProfile>(fleetJson, "fleet.json", root)
            : null;

        var parentChild = package.TetherJson is not null
            ? DeserializeRequiredObject<VehicleParentChildLinkProfile>(package.TetherJson, "tether.json", root)
            : null;

        var rawProfile = new VehicleProfile(
            Manifest: package.Manifest,
            Identity: identity,
            Physical: physical,
            Actuation: actuation,
            Sensors: sensors,
            Simulation: simulation,
            Safety: safety,
            FleetRole: fleetRole,
            ParentChildLink: parentChild);

        VehicleProfileValidator.ValidateAndThrow(rawProfile);

        return rawProfile.Sanitized();
    }

    public IReadOnlyList<VehicleProfile> LoadProfilesFromRoot(
        string profilesRootDirectory,
        bool failOnInvalid = true)
    {
        if (string.IsNullOrWhiteSpace(profilesRootDirectory))
            throw new ArgumentException("Vehicle profiles root directory is empty.", nameof(profilesRootDirectory));

        var root = Path.GetFullPath(profilesRootDirectory);

        if (!Directory.Exists(root))
            return Array.Empty<VehicleProfile>();

        var profiles = new List<VehicleProfile>();

        foreach (var directory in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var manifestPath = Path.Combine(directory, "manifest.json");

            if (!File.Exists(manifestPath))
                continue;

            try
            {
                profiles.Add(LoadProfile(directory));
            }
            catch when (!failOnInvalid)
            {
                // Explicit opt-in best-effort discovery mode.
            }
        }

        return profiles
            .OrderBy(x => x.DisplayName)
            .ThenBy(x => x.ProfileId)
            .ToArray();
    }

    private T DeserializeRequiredObject<T>(string? json, string fileName, string rootDirectory)
    {
        var profileDirName = Path.GetFileName(rootDirectory);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException(
                $"[{profileDirName}] {fileName}: Required vehicle profile JSON file is missing or empty.");
        }

        try
        {
            using var doc = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    $"[{profileDirName}] {fileName}: Root JSON value must be an object, got '{doc.RootElement.ValueKind}'.");
            }

            if (!doc.RootElement.EnumerateObject().Any())
            {
                throw new InvalidDataException(
                    $"[{profileDirName}] {fileName}: JSON object is empty ('{{}}'); missing critical fields cannot be silently defaulted.");
            }

            var value = JsonSerializer.Deserialize<T>(json, _jsonOptions);
            if (value is null)
            {
                throw new InvalidDataException(
                    $"[{profileDirName}] {fileName}: JSON deserialized to null.");
            }

            return value;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"[{profileDirName}] {fileName}: Malformed JSON ({ex.Message}).",
                ex);
        }
    }

    private static void ValidateAuxiliaryJsonObjectIfPresent(string? json, string fileName, string rootDirectory)
    {
        if (json is null)
            return;

        var profileDirName = Path.GetFileName(rootDirectory);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException(
                $"[{profileDirName}] {fileName}: Present JSON file cannot be empty (0 bytes / whitespace).");
        }

        try
        {
            using var doc = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any())
            {
                throw new InvalidDataException(
                    $"[{profileDirName}] {fileName}: Auxiliary JSON file must contain a non-empty JSON object.");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"[{profileDirName}] {fileName}: Malformed JSON ({ex.Message}).",
                ex);
        }
    }

    private static string? ReadOptional(string root, string fileName)
    {
        var path = Path.Combine(root, fileName);

        return File.Exists(path)
            ? File.ReadAllText(path)
            : null;
    }
}

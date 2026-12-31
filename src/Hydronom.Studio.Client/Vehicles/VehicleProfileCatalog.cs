using System.Text.Json;
using System.Text.Json.Nodes;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Vehicles;

public sealed record VehicleMountedDevice(string Id, string Name, string Kind, Vector3SiV1 PositionM,
    Vector3SiV1 DirectionOrRotation, bool Enabled, IReadOnlyList<VehicleProperty> Properties, double MaxForwardThrustN = 0);

/// <summary>One declared profile value. <paramref name="LabelKey"/> is a localisation key.</summary>
public sealed record VehicleProperty(string LabelKey, string Value, string Unit = "");

public sealed record VehiclePropertyGroup(string TitleKey, IReadOnlyList<VehicleProperty> Properties);

/// <summary>Read-only view of a vehicle package. Values come from the package files; nothing is defaulted silently.</summary>
public sealed record VehicleProfileSummary(
    string ProfileId, string VehicleId, string DisplayName, string PlatformKind, string Description, string Directory,
    VizSceneDomainV1 Domain, double LengthM, double WidthM, double HeightM, double CollisionRadiusM, double MassKg,
    IReadOnlyList<VehicleMountedDevice> Actuators, IReadOnlyList<VehicleMountedDevice> Sensors,
    IReadOnlyList<VehiclePropertyGroup> Groups, byte[] RenderModelUtf8, bool HasSail = false, bool IsUserPackage = false,
    double? MaxForwardSpeedMps = null)
{
    /// <summary>Folder that the Runtime must search for this package. Null for a shipped one.</summary>
    public string? ProfilesRoot => IsUserPackage ? Path.GetDirectoryName(Directory) : null;
}

public sealed record VehicleCatalogEntry(string Directory, VehicleProfileSummary? Profile, string? Error);

public static class VehicleProfileCatalog
{
    /// <summary>Lists every package. A broken package stays visible with its error instead of disappearing.</summary>
    public static IReadOnlyList<VehicleCatalogEntry> Scan(string profilesRoot, bool userPackages = false)
    {
        if (!Directory.Exists(profilesRoot)) throw new DirectoryNotFoundException($"Vehicle profiles not found: {profilesRoot}");
        return Directory.EnumerateDirectories(profilesRoot).Order(StringComparer.Ordinal).Select(directory =>
        {
            try { return new VehicleCatalogEntry(directory, Load(directory, userPackages), null); }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or FormatException)
            {
                return new VehicleCatalogEntry(directory, null, e.Message);
            }
        }).ToArray();
    }

    public static VehicleProfileSummary Load(string directory, bool userPackage = false) =>
        Describe(VehiclePackageDocument.Open(directory, readOnly: true), userPackage);

    /// <param name="maxSensorRangeM">Shortens the drawn sensor volumes, for example to inspect a vehicle from near.</param>
    public static VehicleProfileSummary Describe(VehiclePackageDocument package, bool userPackage, double maxSensorRangeM = double.MaxValue)
    {
        string directory = package.Directory;
        JsonObject Read(string name) => package.Read(name) ?? throw new InvalidDataException($"The package has no {name}");
        JsonObject? Part(string name) { var (file, path) = package.Section(name); return package.Get(file, path) as JsonObject; }

        var identity = Read("identity.json");
        var physical = Read("physical.json");
        var actuation = Read("actuation.json");
        var sensing = Read("sensors.json");
        var simulation = Read("simulation.json");
        var safety = Read("safety.json");
        string profileId = Text(identity, "profileId"), kind = Text(identity, "platformKind");
        var mass = Child(physical, "mass");
        var buoyancy = Part("buoyancy");
        var limits = safety["operationalLimits"] as JsonObject;
        var tags = actuation["tags"] as JsonObject;

        var actuators = Items(actuation, "thrusters").Select(t => new VehicleMountedDevice(
            Text(t, "id"), Optional(t, "name") ?? Text(t, "id"), Optional(t, "kind") ?? "Thruster", Vector(t, "positionM"), Vector(t, "direction"),
            Flag(t, "isEnabled"),
            [
                new("prop.maxForwardThrust", Show(t, "maxForwardThrustN"), "N"), new("prop.maxReverseThrust", Show(t, "maxReverseThrustN"), "N"),
                new("prop.position", Show(Vector(t, "positionM")), "m"), new("prop.direction", Show(Vector(t, "direction"))),
                new("prop.channel", Show(t, "channel"))
            ], OptionalNumber(t, "maxForwardThrustN"))).ToArray();
        var sensors = Items(sensing, "sensors").Select(s => new VehicleMountedDevice(
            Text(s, "id"), Optional(s, "name") ?? Text(s, "id"), Text(s, "kind"), Vector(s, "positionM"), Vector(s, "rotationDeg"), Flag(s, "isEnabled"),
            [
                new("prop.rate", Show(s, "updateRateHz"), "Hz"), new("prop.position", Show(Vector(s, "positionM")), "m"),
                new("prop.rotation", Show(Vector(s, "rotationDeg")), "°"), new("prop.fov", Show(s, "fieldOfViewDeg"), "°"),
                new("prop.range", Show(s, "rangeM"), "m"), new("prop.requiredForAutonomy", Show(s, "isRequiredForAutonomy"))
            ])).ToArray();

        double length = Number(physical, "lengthM"), width = Number(physical, "widthM"), height = Number(physical, "heightM");
        double radius = Number(physical, "collisionRadiusM"), massKg = Number(mass, "massKg");
        if (length <= 0 || width <= 0 || height <= 0 || massKg <= 0) throw new InvalidDataException($"{profileId}: dimensions and mass must be positive");

        VehiclePropertyGroup[] groups =
        [
            new("group.identity",
            [
                new("prop.profileId", profileId), new("prop.vehicleId", Text(identity, "vehicleId")), new("prop.platform", kind),
                new("prop.revision", Show(identity, "revision"))
            ]),
            new("group.body",
            [
                new("prop.dimensions", FormattableString.Invariant($"{length:0.###} × {width:0.###} × {height:0.###}"), "m"),
                new("prop.mass", Format(massKg), "kg"), new("prop.centerOfMass", Show(Vector(mass, "centerOfMassM")), "m"),
                new("prop.inertia", Show(Vector(mass, "inertiaKgM2")), "kg·m²"), new("prop.collisionRadius", Format(radius), "m")
            ]),
            new("group.hydrodynamics", Part("hydrodynamics") is not { } hydro ? [] :
            [
                new("prop.linearDrag", Show(Vector(hydro, "linearDrag")), "N·s/m"), new("prop.quadraticDrag", Show(Vector(hydro, "quadraticDrag")), "N·s²/m²"),
                new("prop.dragSource", Optional(physical["tags"] as JsonObject, "dragSource") ?? "—")
            ]),
            new("group.limits", limits is null ? [] :
            [
                new("prop.maxSpeed", Show(limits, "maxForwardSpeedMps"), "m/s"), new("prop.maxYawRate", Show(limits, "maxYawRateDegps"), "°/s"),
                new("prop.physicsModel", Show(simulation, "physicsModel"))
            ])
        ];

        string layout = Optional(tags, "layout") ?? "";
        bool sail = Optional(tags, "hasSail") == "true" || Optional(tags, "propulsionMode") == "wind_sail";
        if (sail) layout += " sail";
        var model = new JsonObject
        {
            ["profileId"] = profileId, ["platformKind"] = kind, ["layout"] = layout,
            ["lengthM"] = length, ["widthM"] = width, ["heightM"] = height, ["collisionRadiusM"] = radius,
            ["centerOfMass"] = Triple(Vector(mass, "centerOfMassM")),
            ["centerOfBuoyancy"] = buoyancy?["centerOfBuoyancyM"] is JsonObject && Flag(buoyancy, "enabled") ? Triple(Vector(buoyancy, "centerOfBuoyancyM")) : null,
            ["thrusters"] = new JsonArray(actuators.Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.Id, ["position"] = Triple(t.PositionM), ["direction"] = Triple(t.DirectionOrRotation),
                ["maxThrustN"] = t.MaxForwardThrustN
            }).ToArray()),
            ["sensors"] = new JsonArray(Items(sensing, "sensors").Zip(sensors).Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Second.Id, ["kind"] = s.Second.Kind, ["position"] = Triple(s.Second.PositionM),
                ["rotationDeg"] = Triple(s.Second.DirectionOrRotation),
                ["fovDeg"] = OptionalNumber(s.First, "fieldOfViewDeg"), ["rangeM"] = Math.Min(OptionalNumber(s.First, "rangeM"), maxSensorRangeM)
            }).ToArray())
        };
        // What a rescue vehicle carries for others: a deck to land on, and places for relief kits.
        var carries = physical["tags"] as JsonObject;
        double Tag(string name) => double.TryParse(Optional(carries, name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : 0;
        if (Tag("deckLengthM") > 0 && Tag("deckWidthM") > 0) model["deck"] = new JsonObject { ["lengthM"] = Tag("deckLengthM"), ["widthM"] = Tag("deckWidthM"), ["heightM"] = Tag("deckHeightM") };
        if (Tag("payloadKits") >= 1) model["kitPlaces"] = (int)Tag("payloadKits");
        if (package.Get(VehiclePackageDocument.VisualFile, "mesh") is JsonObject mesh)
            model["mesh"] = new JsonObject
            {
                ["file"] = Path.Combine(directory, VehiclePackageDocument.ModelFolder, Path.GetFileName(Text(mesh, "file"))), ["scale"] = Number(mesh, "scale"),
                ["rotationDeg"] = Triple(Vector(mesh, "rotationDeg")), ["offsetM"] = Triple(Vector(mesh, "offsetM"))
            };

        return new VehicleProfileSummary(profileId, Text(identity, "vehicleId"), Optional(identity, "displayName") ?? profileId, kind,
            Optional(identity, "description") ?? "", directory, DomainOf(Text(simulation, "medium")), length, width, height, radius, massKg,
            actuators, sensors, groups, JsonSerializer.SerializeToUtf8Bytes(model), sail, userPackage,
            limits?["maxForwardSpeedMps"] is JsonValue top && top.TryGetValue<double>(out double speed) ? speed : null);
    }

    private static VizSceneDomainV1 DomainOf(string medium) => medium switch
    {
        "SurfaceWater" => VizSceneDomainV1.SurfaceSea,
        "Underwater" => VizSceneDomainV1.Underwater,
        "Ground" => VizSceneDomainV1.GroundTerrain,
        "Air" => VizSceneDomainV1.AerialSky,
        _ => throw new InvalidDataException($"Unknown simulation medium '{medium}'")
    };

    private static JsonArray Triple(Vector3SiV1 v) => [v.X, v.Y, v.Z];
    private static JsonObject Child(JsonObject o, string name) => o[name] as JsonObject ?? throw new InvalidDataException($"Missing '{name}'");
    private static IEnumerable<JsonObject> Items(JsonObject o, string name) => (o[name] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static string? Optional(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static string Text(JsonObject o, string name) => Optional(o, name) is { Length: > 0 } s ? s : throw new InvalidDataException($"Missing '{name}'");
    private static bool Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static double OptionalNumber(JsonObject o, string name) => o[name] is null ? 0 : Number(o, name);

    private static double Number(JsonObject o, string name)
    {
        double value = o[name]?.GetValue<double>() ?? throw new InvalidDataException($"Missing '{name}'");
        return double.IsFinite(value) ? value : throw new InvalidDataException($"'{name}' is not finite");
    }

    private static Vector3SiV1 Vector(JsonObject o, string name)
    {
        var v = Child(o, name);
        return new(Number(v, "x"), Number(v, "y"), Number(v, "z"));
    }

    private static string Format(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    private static string Show(Vector3SiV1 v) => $"{Format(v.X)}, {Format(v.Y)}, {Format(v.Z)}";
    private static string Show(JsonObject o, string name) => o[name] switch
    {
        null => "—",
        JsonValue v when v.TryGetValue<double>(out var d) => Format(d),
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "✓" : "✕",
        var other => other.ToString()
    };
}

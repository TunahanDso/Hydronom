using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.VehicleEngineering;

/// <summary>
/// Manages the end-to-end vehicle engineering lifecycle:
/// 1. Blank vehicle creation (zero leaked identity/motors/electronics/hidden physics from any other vehicle)
/// 2. Explicit visible starter assumptions
/// 3. Component editing, duplication, symmetric mirroring (Y -> -Y), locking, undoable project snapshots
/// 4. Atomic draft persistence (preserving prior valid files if a write is interrupted)
/// 5. Deterministic design fingerprinting & stale-validation invalidation
/// 6. Exporting complete designs to standard Hydronom vehicle packages (hydronom.vehicle-profile.v1) without touching schema
/// </summary>
public static partial class VehicleProjectWorkflow
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>Creates a truly empty vehicle engineering project with zero inherited components or hidden coefficients.</summary>
    public static VehicleEngineeringProject CreateBlankProject(
        string displayName,
        VehicleFamily family = VehicleFamily.SurfaceVessel,
        double lengthM = 1.20,
        double widthM = 0.65,
        double heightM = 0.32,
        string? customProfileId = null,
        string? manufacturer = null,
        string? model = null)
    {
        displayName = (displayName ?? "").Trim();
        if (displayName.Length is 0 or > 80)
            throw new InvalidDataException("Vehicle display name must have 1 to 80 characters.");

        string profileId = string.IsNullOrWhiteSpace(customProfileId) ? Slug(displayName) : Slug(customProfileId);
        string vehicleId = profileId.Replace('_', '-');

        var assumptions = new List<ExplicitAssumptionRecord>
        {
            new("axis_convention", "Gövde eksen sözleşmesi", "Body axis convention",
                "FLU (+X İleri, +Y Sol/İskele, +Z Yukarı)", ValueProvenance.UserInput, EditableByUser: false),
            new("empty_start", "Başlangıç bileşen durumu", "Initial component state",
                "0 itici, 0 sensör, 0 kopyalanmış katsayı (tamamen boş başlangıç)", ValueProvenance.Calculated, EditableByUser: false),
            new("visual_mesh_separation", "Görsel geometri ayrımı", "Visual geometry separation",
                "Görsel mesh tek başına kütleyi, hidrodinamiği veya çarpışma yarıçapını değiştirmez.", ValueProvenance.Calculated, EditableByUser: false)
        };

        if (family == VehicleFamily.SurfaceVessel)
        {
            assumptions.Add(new("default_medium", "Çalışma ortamı", "Operating medium",
                "SurfaceWater (tatlı su 1000 kg/m³ veya deniz suyu 1025 kg/m³ gövde eklendiğinde seçilir)",
                ValueProvenance.SampleAssumption, EditableByUser: true));
        }
        else
        {
            assumptions.Add(new("family_scope", "Aile kapsam notu", "Family scope notice",
                $"{family}: Genel kütle/atalet/itici/enerji hesapları etkin; bu aileye özgü aerodinamik/zemin/derinlik analizleri P14A kapsamında değildir.",
                ValueProvenance.Calculated, EditableByUser: false));
        }

        double collisionRadius = Math.Round(0.5 * Math.Sqrt(lengthM * lengthM + widthM * widthM), 3);

        return new VehicleEngineeringProject(
            Schema: VehicleEngineeringProject.CurrentSchema,
            ProjectId: Guid.NewGuid().ToString("N")[..12],
            ProfileId: profileId,
            VehicleId: vehicleId,
            DisplayName: displayName,
            Manufacturer: string.IsNullOrWhiteSpace(manufacturer) ? "YTÜ CORE" : manufacturer.Trim(),
            Model: string.IsNullOrWhiteSpace(model) ? displayName : model.Trim(),
            Revision: "1.0.0",
            Description: "",
            Family: family,
            AxisConvention: "FLU",
            BodyReferenceNote: VehicleEngineeringProject.CanonicalFluNote,
            LengthM: lengthM,
            WidthM: widthM,
            HeightM: heightM,
            CollisionRadiusM: collisionRadius,
            MassMode: MassBreakdownMode.ComponentSum,
            DeclaredUnbrokenMassKg: null,
            DeclaredUnbrokenCenterOfMassM: null,
            DeclaredUnbrokenInertiaKgM2: null,
            Components: [],
            Assumptions: assumptions,
            HasVisualMeshOnlyGeometry: false,
            VisualMeshNote: "Visual mesh is strictly cosmetic and never alters mass, inertia, hydrodynamics, or collision radius.",
            RuntimeValidationState: ValidationState.NotValidated,
            ValidatedFingerprint: null,
            ValidationHistory: []);
    }

    /// <summary>Duplicates a project with an independent profile ID and vehicle ID while keeping all engineering components.</summary>
    public static VehicleEngineeringProject DuplicateProject(VehicleEngineeringProject source, string newDisplayName, Func<string, bool>? isProfileIdTaken = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        newDisplayName = (newDisplayName ?? "").Trim();
        if (newDisplayName.Length is 0 or > 80)
            throw new InvalidDataException("Vehicle display name must have 1 to 80 characters.");

        string stem = Slug(newDisplayName);
        string id = stem;
        for (int n = 2; (isProfileIdTaken?.Invoke(id) ?? false) || string.Equals(id, source.ProfileId, StringComparison.OrdinalIgnoreCase); n++)
            id = $"{stem}_{n}";

        return source with
        {
            ProjectId = Guid.NewGuid().ToString("N")[..12],
            ProfileId = id,
            VehicleId = id.Replace('_', '-'),
            DisplayName = newDisplayName,
            RuntimeValidationState = ValidationState.NotValidated,
            ValidatedFingerprint = null,
            ValidationHistory = []
        };
    }

    /// <summary>Computes a deterministic SHA-256 fingerprint of engineering inputs so any edit marks prior Runtime validation as Stale.</summary>
    public static string ComputeDesignFingerprint(VehicleEngineeringProject project)
    {
        var canonical = project with
        {
            RuntimeValidationState = ValidationState.NotValidated,
            ValidatedFingerprint = null,
            ValidationHistory = []
        };
        string json = JsonSerializer.Serialize(canonical, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant()[..16];
    }

    /// <summary>Marks an edited project's prior validation state as Stale whenever its engineering fingerprint changes.</summary>
    public static VehicleEngineeringProject MarkEdited(VehicleEngineeringProject edited)
    {
        string fp = ComputeDesignFingerprint(edited);
        if (edited.ValidatedFingerprint is not null && !string.Equals(edited.ValidatedFingerprint, fp, StringComparison.Ordinal))
        {
            return edited with { RuntimeValidationState = ValidationState.Stale };
        }
        return edited;
    }

    public static VehicleEngineeringProject RecordValidationResult(
        VehicleEngineeringProject project,
        bool valid,
        IReadOnlyList<string> errors,
        IReadOnlyList<string> warnings,
        string validatorSource)
    {
        string fp = ComputeDesignFingerprint(project);
        var snap = new ValidationSnapshot(DateTimeOffset.UtcNow, fp, valid, errors.ToArray(), warnings.ToArray(), validatorSource);
        var history = project.ValidationHistory.Append(snap).ToArray();
        return project with
        {
            RuntimeValidationState = valid ? ValidationState.Valid : ValidationState.Invalid,
            ValidatedFingerprint = fp,
            ValidationHistory = history
        };
    }

    /// <summary>Can only launch SIL when Runtime validation passed AND matches the current design fingerprint.</summary>
    public static bool IsReadyForSil(VehicleEngineeringProject project) =>
        project.RuntimeValidationState == ValidationState.Valid &&
        string.Equals(project.ValidatedFingerprint, ComputeDesignFingerprint(project), StringComparison.Ordinal);

    /// <summary>Adds a symmetric mirror copy of a component across the vehicle centerline (Y -> -Y, roll/yaw mirrored).</summary>
    public static EngineeringComponent CreateSymmetricMirror(EngineeringComponent source, string newId, string newName, string? newChannel = null)
    {
        var mirroredPos = new Vector3SiV1(source.PositionM.X, -source.PositionM.Y, source.PositionM.Z);
        var mirroredLocalCom = new Vector3SiV1(source.LocalCenterOfMassM.X, -source.LocalCenterOfMassM.Y, source.LocalCenterOfMassM.Z);
        var mirroredRot = new Vector3SiV1(-source.RotationDeg.X, source.RotationDeg.Y, -source.RotationDeg.Z);

        ThrusterComponentSpec? mirroredThruster = source.Thruster is { } t
            ? t with
            {
                DirectionFlu = new Vector3SiV1(t.DirectionFlu.X, -t.DirectionFlu.Y, t.DirectionFlu.Z),
                Channel = string.IsNullOrWhiteSpace(newChannel) ? $"{t.Channel}_mirror" : newChannel.Trim()
            }
            : null;

        string? mirroredBus = string.IsNullOrWhiteSpace(source.BusAddress) ? source.BusAddress : $"{source.BusAddress}_mirror";

        return source with
        {
            Id = newId,
            Name = newName,
            IsLocked = false,
            PositionM = mirroredPos,
            LocalCenterOfMassM = mirroredLocalCom,
            RotationDeg = mirroredRot,
            BusAddress = mirroredBus,
            Thruster = mirroredThruster
        };
    }

    public static string FreeComponentId(VehicleEngineeringProject project, string stem)
    {
        var used = project.Components.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string clean = Slug(stem);
        int n = 1;
        while (used.Contains($"{clean}_{n}")) n++;
        return $"{clean}_{n}";
    }

    // ---- Atomic Draft Persistence ----------------------------------------------------------------------------
    public static void SaveDraft(VehicleEngineeringProject project, string draftFilePath)
    {
        ArgumentNullException.ThrowIfNull(project);
        string json = JsonSerializer.Serialize(project, JsonOptions);
        AtomicFile.WriteAllText(draftFilePath, json);
    }

    public static VehicleEngineeringProject LoadDraft(string draftFilePath)
    {
        string json = File.ReadAllText(draftFilePath);
        var loaded = JsonSerializer.Deserialize<VehicleEngineeringProject>(json, JsonOptions)
            ?? throw new InvalidDataException($"Could not deserialize engineering project from '{draftFilePath}'.");
        if (!string.Equals(loaded.Schema, VehicleEngineeringProject.CurrentSchema, StringComparison.Ordinal))
            throw new InvalidDataException($"Unsupported engineering project schema '{loaded.Schema}'.");
        return loaded;
    }

    // ---- Export to Standard Hydronom Runtime Package (hydronom.vehicle-profile.v1) ---------------------------
    /// <summary>
    /// Exports a valid engineering project into a standard Hydronom vehicle package directory plus separate
    /// <c>studio-engineering.json</c>. Refuses to write/overwrite a package when blocking engineering errors exist
    /// so any previous valid package on disk remains untouched.
    /// </summary>
    public static VehiclePackageDocument ExportToPackage(VehicleEngineeringProject project, string packageDirectory, VehicleEngineeringReport? precomputedReport = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        string fp = ComputeDesignFingerprint(project);
        var report = precomputedReport ?? EngineeringMath.Analyze(project, fp);

        if (report.HasBlockingErrors)
        {
            string summary = string.Join("; ", report.Findings.Where(f => f.Severity == DiagnosticSeverity.Error).Select(f => $"{f.Code}: {f.MessageEn}"));
            throw new InvalidDataException($"Cannot export invalid draft '{project.ProfileId}' to a Runtime vehicle package: {summary}");
        }

        // Preserve any unknown fields if updating an existing package directory
        VehiclePackageDocument? existing = File.Exists(Path.Combine(packageDirectory, "manifest.json"))
            ? VehiclePackageDocument.Open(packageDirectory, readOnly: false)
            : null;

        var hullSpec = project.Components.FirstOrDefault(c => c.IsEnabled && c.Category == ComponentCategory.Hull && c.Hull != null)?.Hull;
        var diagI = report.MassAndInertia.RuntimeDiagonalInertiaKgM2;
        var com = report.MassAndInertia.CenterOfMassM;

        string platformKind = project.Family switch
        {
            VehicleFamily.SurfaceVessel => "SurfaceVessel",
            VehicleFamily.UnderwaterVehicle => "UnderwaterVehicle",
            VehicleFamily.GroundVehicle => "GroundVehicle",
            VehicleFamily.AerialVehicle => "AerialVehicle",
            _ => "SurfaceVessel"
        };
        string medium = project.Family switch
        {
            VehicleFamily.SurfaceVessel => "SurfaceWater",
            VehicleFamily.UnderwaterVehicle => "Underwater",
            VehicleFamily.GroundVehicle => "Ground",
            VehicleFamily.AerialVehicle => "Air",
            _ => "SurfaceWater"
        };
        string physicsModel = project.Family switch
        {
            VehicleFamily.SurfaceVessel => "surface_catamaran_6dof_v1",
            VehicleFamily.UnderwaterVehicle => "underwater_6dof_v1",
            VehicleFamily.GroundVehicle => "ground_diff_drive_v1",
            VehicleFamily.AerialVehicle => "aerial_vtol_6dof_v1",
            _ => "surface_catamaran_6dof_v1"
        };

        static JsonObject V(Vector3SiV1 v) => new()
        {
            ["x"] = Math.Round(v.X, 6) + 0.0,
            ["y"] = Math.Round(v.Y, 6) + 0.0,
            ["z"] = Math.Round(v.Z, 6) + 0.0
        };

        JsonObject CloneOrNew(string fileName) => existing?.Read(fileName)?.DeepClone() as JsonObject ?? new JsonObject();

        // 1. manifest.json
        var manifest = CloneOrNew("manifest.json");
        manifest["schema"] = VehiclePackageDocument.Schema;
        manifest["profileId"] = project.ProfileId;
        manifest["name"] = project.DisplayName;
        manifest["version"] = string.IsNullOrWhiteSpace(project.Revision) ? "1.0.0" : project.Revision;
        manifest["platformKind"] = platformKind;
        manifest["includes"] = new JsonArray("identity.json", "physical.json", "actuation.json", "sensors.json", "simulation.json", "safety.json");

        // 2. identity.json
        var identity = CloneOrNew("identity.json");
        identity["profileId"] = project.ProfileId;
        identity["vehicleId"] = project.VehicleId;
        identity["displayName"] = project.DisplayName;
        identity["manufacturer"] = project.Manufacturer;
        identity["model"] = project.Model;
        identity["revision"] = project.Revision;
        identity["platformKind"] = platformKind;
        identity["role"] = project.Family == VehicleFamily.SurfaceVessel ? "surface_vessel" : platformKind.ToLowerInvariant();
        identity["description"] = project.Description;

        // 3. physical.json
        var physical = CloneOrNew("physical.json");
        physical["lengthM"] = Math.Round(project.LengthM, 4);
        physical["widthM"] = Math.Round(project.WidthM, 4);
        physical["heightM"] = Math.Round(project.HeightM, 4);
        physical["collisionRadiusM"] = Math.Round(project.CollisionRadiusM, 4);
        physical["mass"] = new JsonObject
        {
            ["massKg"] = Math.Round(report.MassAndInertia.TotalMassKg, 4),
            ["centerOfMassM"] = V(com),
            ["inertiaKgM2"] = V(diagI)
        };

        bool useBuoyancy = project.Family is VehicleFamily.SurfaceVessel or VehicleFamily.UnderwaterVehicle;
        if (useBuoyancy)
        {
            double density = hullSpec?.FluidDensityKgM3 is > 0 ? hullSpec.FluidDensityKgM3 : 1000.0;
            // Displaced volume matching equilibrium buoyancy (never artificially bigger than max submerged volume if specified)
            double displaced = report.Hydrostatics.RequiredDisplacedVolumeM3 ?? (report.MassAndInertia.TotalMassKg / density);
            if (hullSpec?.MaxSubmergedVolumeM3 is > 0) displaced = Math.Min(displaced, hullSpec.MaxSubmergedVolumeM3.Value);
            var cb = hullSpec?.CenterOfBuoyancyM ?? new Vector3SiV1(com.X, com.Y, com.Z + 0.03);
            physical["buoyancy"] = new JsonObject
            {
                ["enabled"] = true,
                ["displacedVolumeM3"] = Math.Round(displaced, 6),
                ["centerOfBuoyancyM"] = V(cb),
                ["fluidDensityKgM3"] = Math.Round(density, 2),
                ["neutralBuoyancyErrorKg"] = 0.0,
                ["isApproximatelyNeutrallyBuoyant"] = project.Family == VehicleFamily.UnderwaterVehicle
            };
        }

        var linDrag = hullSpec?.LinearDrag ?? new Vector3SiV1(6.0, 18.0, 26.0);
        var quadDrag = hullSpec?.QuadraticDrag ?? new Vector3SiV1(11.0, 35.0, 42.0);
        var angLin = hullSpec?.AngularLinearDrag ?? new Vector3SiV1(1.2, 1.8, 3.2);
        var angQuad = hullSpec?.AngularQuadraticDrag ?? new Vector3SiV1(0.8, 1.2, 5.8);
        var addedMass = hullSpec?.AddedMassKg ?? new Vector3SiV1(2.0, 5.0, 5.5);
        physical["hydrodynamics"] = new JsonObject
        {
            ["enabled"] = true,
            ["linearDrag"] = V(linDrag),
            ["quadraticDrag"] = V(quadDrag),
            ["angularLinearDrag"] = V(angLin),
            ["angularQuadraticDrag"] = V(angQuad),
            ["addedMassSurgeKg"] = Math.Round(addedMass.X, 4),
            ["addedMassSwayKg"] = Math.Round(addedMass.Y, 4),
            ["addedMassHeaveKg"] = Math.Round(addedMass.Z, 4)
        };
        var physTags = physical["tags"] as JsonObject ?? new JsonObject();
        physTags["coordinateConvention"] = "FLU";
        physTags["massSource"] = "CalculatedFromComponents";
        physTags["dragSource"] = (hullSpec?.HydroProvenance ?? ValueProvenance.SampleAssumption).ToString();
        physical["tags"] = physTags;

        // 4. actuation.json
        var actuation = CloneOrNew("actuation.json");
        actuation["enabled"] = true;
        actuation["hasRudder"] = false;
        actuation["hasDifferentialThrust"] = report.Actuation.EnabledThrusterCount >= 2;
        actuation["hasVectoring"] = false;
        var thrusterArr = new JsonArray();
        int chIdx = 0;
        foreach (var comp in project.Components.Where(c => c.Category == ComponentCategory.Thruster && c.Thruster != null))
        {
            var t = comp.Thruster!;
            string ch = string.IsNullOrWhiteSpace(t.Channel) ? $"pwm_{chIdx}" : t.Channel;
            chIdx++;
            thrusterArr.Add(new JsonObject
            {
                ["id"] = comp.Id,
                ["name"] = comp.Name,
                ["kind"] = "Thruster",
                ["positionM"] = V(comp.PositionM),
                ["direction"] = V(t.DirectionFlu),
                ["maxForwardThrustN"] = Math.Round(t.MaxForwardThrustN, 4),
                ["maxReverseThrustN"] = Math.Round(t.CanReverse ? t.MaxReverseThrustN : 0.0, 4),
                ["canReverse"] = t.CanReverse,
                ["isEnabled"] = comp.IsEnabled,
                ["channel"] = ch,
                ["reactionTorquePerNewtonM"] = Math.Round(t.ReactionTorquePerNewtonM, 6),
                ["tags"] = new JsonObject { ["provenance"] = t.SpecProvenance.ToString() }
            });
        }
        actuation["thrusters"] = thrusterArr;

        // 5. sensors.json
        var sensors = CloneOrNew("sensors.json");
        sensors["enabled"] = true;
        var sensorArr = new JsonArray();
        foreach (var comp in project.Components.Where(c => c.Sensor != null))
        {
            var s = comp.Sensor!;
            sensorArr.Add(new JsonObject
            {
                ["id"] = comp.Id,
                ["name"] = comp.Name,
                ["kind"] = s.RuntimeSensorKind,
                ["positionM"] = V(comp.PositionM),
                ["rotationDeg"] = V(comp.RotationDeg),
                ["fieldOfViewDeg"] = Math.Round(s.FieldOfViewDeg, 2),
                ["rangeM"] = Math.Round(s.RangeM, 2),
                ["updateRateHz"] = Math.Round(s.UpdateRateHz, 2),
                ["isPrimary"] = s.IsPrimary,
                ["isRequiredForAutonomy"] = s.IsRequiredForAutonomy,
                ["isEnabled"] = comp.IsEnabled,
                ["sourceName"] = string.IsNullOrWhiteSpace(s.SourceName) ? comp.Id : s.SourceName,
                ["tags"] = new JsonObject { ["coordinateConvention"] = "FLU", ["provenance"] = s.SpecProvenance.ToString() }
            });
        }
        // If battery exists and no explicit BatteryMonitor sensor was added, add a monitoring entry if safety requires it (or keep requiresBatteryMonitor false if none)
        sensors["sensors"] = sensorArr;

        // 6. simulation.json
        var simulation = CloneOrNew("simulation.json");
        simulation["medium"] = medium;
        simulation["physicsModel"] = physicsModel;
        simulation["defaultTimeStepSeconds"] = 0.02;
        simulation["maxSimulationSpeedMps"] = Math.Round(Math.Max(project.MaxForwardSpeedMps * 1.2, 1.5), 2);
        simulation["maxSimulationAngularSpeedDegps"] = Math.Round(Math.Max(project.MaxYawRateDegps * 1.3, 90.0), 1);
        simulation["enableGravity"] = true;
        simulation["enableBuoyancy"] = useBuoyancy;
        simulation["enableHydrodynamicDrag"] = true;
        simulation["enableCollision"] = true;
        simulation["enableTetherSimulation"] = false;

        // 7. safety.json
        var safety = CloneOrNew("safety.json");
        safety["enabled"] = true;
        safety["requiresEmergencyStop"] = true;
        safety["requiresLeakSensor"] = false;
        safety["requiresDepthSensor"] = report.SensorsAndInterfaces.HasDepthSensor;
        safety["requiresBatteryMonitor"] = report.SensorsAndInterfaces.HasBatteryMonitor;
        safety["stopThrustersOnCommsLoss"] = true;
        safety["surfaceOnCommsLoss"] = false;
        safety["holdPositionOnCommsLoss"] = false;
        safety["commsLossTimeoutSeconds"] = 2.0;
        safety["operationalLimits"] = new JsonObject
        {
            ["maxForwardSpeedMps"] = Math.Round(project.MaxForwardSpeedMps, 2),
            ["maxReverseSpeedMps"] = Math.Round(project.MaxReverseSpeedMps, 2),
            ["maxLateralSpeedMps"] = 0.0,
            ["maxVerticalSpeedMps"] = project.Family is VehicleFamily.UnderwaterVehicle or VehicleFamily.AerialVehicle ? 1.0 : 0.0,
            ["maxYawRateDegps"] = Math.Round(project.MaxYawRateDegps, 1),
            ["maxRollDeg"] = 20.0,
            ["maxPitchDeg"] = 20.0,
            ["maxDepthM"] = project.Family == VehicleFamily.UnderwaterVehicle ? 20.0 : 0.0,
            ["minDepthM"] = 0.0,
            ["maxOperatingTimeSeconds"] = Math.Round(project.MaxOperatingTimeSeconds, 1),
            ["minBatteryPercent"] = Math.Round(project.MinBatteryPercent, 1)
        };

        // Write atomically via staging temp files inside target directory
        Directory.CreateDirectory(packageDirectory);
        var writeMap = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
        {
            ["manifest.json"] = manifest,
            ["identity.json"] = identity,
            ["physical.json"] = physical,
            ["actuation.json"] = actuation,
            ["sensors.json"] = sensors,
            ["simulation.json"] = simulation,
            ["safety.json"] = safety
        };
        var writeOpts = new JsonSerializerOptions { WriteIndented = true };
        foreach (var (name, obj) in writeMap)
            AtomicFile.WriteAllText(Path.Combine(packageDirectory, name), obj.ToJsonString(writeOpts));

        // Store designer-specific project data in separate versioned file (never alters Runtime schema)
        SaveDraft(project, Path.Combine(packageDirectory, VehicleEngineeringProject.ProjectFileName));

        return VehiclePackageDocument.Open(packageDirectory, readOnly: false);
    }

    /// <summary>Opens a package directory into an engineering project: reads studio-engineering.json if present, otherwise wraps the profile safely in ProfileDeclaredUnbroken mode.</summary>
    public static VehicleEngineeringProject LoadFromPackageDirectory(string packageDirectory)
    {
        string engPath = Path.Combine(packageDirectory, VehicleEngineeringProject.ProjectFileName);
        if (File.Exists(engPath))
            return LoadDraft(engPath);

        var doc = VehiclePackageDocument.Open(packageDirectory, readOnly: true);
        static double Num(VehiclePackageDocument d, string file, string path, double fallback = 0) =>
            d.Get(file, path) is JsonValue v && v.TryGetValue<double>(out double x) ? x : fallback;
        static Vector3SiV1 Vec(VehiclePackageDocument d, string file, string path) =>
            new(Num(d, file, path + ".x"), Num(d, file, path + ".y"), Num(d, file, path + ".z"));
        static string Str(VehiclePackageDocument d, string file, string path, string fallback = "") =>
            d.Get(file, path) is JsonValue v && v.TryGetValue<string>(out string? s) ? s : fallback;

        string pk = Str(doc, "identity.json", "platformKind", "SurfaceVessel");
        var family = pk switch
        {
            "UnderwaterVehicle" or "MiniRov" => VehicleFamily.UnderwaterVehicle,
            "GroundVehicle" => VehicleFamily.GroundVehicle,
            "AerialVehicle" => VehicleFamily.AerialVehicle,
            _ => VehicleFamily.SurfaceVessel
        };

        var comps = new List<EngineeringComponent>();
        if (doc.Get("actuation.json", "thrusters") is JsonArray thArr)
        {
            for (int i = 0; i < thArr.Count; i++)
            {
                string pfx = $"thrusters.{i}";
                comps.Add(new EngineeringComponent(
                    Id: Str(doc, "actuation.json", pfx + ".id", $"thruster_{i + 1}"),
                    Name: Str(doc, "actuation.json", pfx + ".name", $"Thruster {i + 1}"),
                    Category: ComponentCategory.Thruster,
                    CatalogItemId: null, CatalogSnapshotVersion: null,
                    IsEnabled: doc.Get("actuation.json", pfx + ".isEnabled")?.GetValue<bool>() ?? true,
                    IsLocked: false,
                    MassKg: new TrackedScalar(0, "kg", ValueProvenance.Unknown, "Included in unbroken profile mass"),
                    SizeM: new(0.1, 0.1, 0.1), LocalCenterOfMassM: new(0, 0, 0),
                    PositionM: Vec(doc, "actuation.json", pfx + ".positionM"),
                    RotationDeg: new(0, 0, 0),
                    InertiaKind: InertiaApproximationKind.PointMass,
                    Thruster: new ThrusterComponentSpec(
                        DirectionFlu: Vec(doc, "actuation.json", pfx + ".direction"),
                        MaxForwardThrustN: Num(doc, "actuation.json", pfx + ".maxForwardThrustN"),
                        MaxReverseThrustN: Num(doc, "actuation.json", pfx + ".maxReverseThrustN"),
                        CanReverse: doc.Get("actuation.json", pfx + ".canReverse")?.GetValue<bool>() ?? false,
                        Channel: Str(doc, "actuation.json", pfx + ".channel"),
                        PowerCurveKnown: false,
                        ReactionTorquePerNewtonM: Num(doc, "actuation.json", pfx + ".reactionTorquePerNewtonM"),
                        SpecProvenance: ValueProvenance.UserInput)));
            }
        }

        if (doc.Get("sensors.json", "sensors") is JsonArray sArr)
        {
            for (int i = 0; i < sArr.Count; i++)
            {
                string pfx = $"sensors.{i}";
                string kind = Str(doc, "sensors.json", pfx + ".kind", "Custom");
                var cat = kind switch
                {
                    "Imu" => ComponentCategory.Imu,
                    "Gps" or "Gnss" or "RtkGps" => ComponentCategory.Gnss,
                    "Camera" or "StereoCamera" or "ThermalCamera" => ComponentCategory.Camera,
                    "Lidar" => ComponentCategory.Lidar,
                    "Sonar" or "ImagingSonar" => ComponentCategory.Sonar,
                    _ => ComponentCategory.FixedPayload
                };
                comps.Add(new EngineeringComponent(
                    Id: Str(doc, "sensors.json", pfx + ".id", $"sensor_{i + 1}"),
                    Name: Str(doc, "sensors.json", pfx + ".name", $"Sensor {i + 1}"),
                    Category: cat, CatalogItemId: null, CatalogSnapshotVersion: null,
                    IsEnabled: doc.Get("sensors.json", pfx + ".isEnabled")?.GetValue<bool>() ?? true,
                    IsLocked: false,
                    MassKg: new TrackedScalar(0, "kg", ValueProvenance.Unknown, "Included in unbroken profile mass"),
                    SizeM: new(0.08, 0.08, 0.06), LocalCenterOfMassM: new(0, 0, 0),
                    PositionM: Vec(doc, "sensors.json", pfx + ".positionM"),
                    RotationDeg: Vec(doc, "sensors.json", pfx + ".rotationDeg"),
                    InertiaKind: InertiaApproximationKind.PointMass,
                    Sensor: new SensorComponentSpec(
                        RuntimeSensorKind: kind,
                        FieldOfViewDeg: Num(doc, "sensors.json", pfx + ".fieldOfViewDeg"),
                        RangeM: Num(doc, "sensors.json", pfx + ".rangeM"),
                        UpdateRateHz: Num(doc, "sensors.json", pfx + ".updateRateHz", 10),
                        IsPrimary: doc.Get("sensors.json", pfx + ".isPrimary")?.GetValue<bool>() ?? false,
                        IsRequiredForAutonomy: doc.Get("sensors.json", pfx + ".isRequiredForAutonomy")?.GetValue<bool>() ?? false,
                        SourceName: Str(doc, "sensors.json", pfx + ".sourceName"),
                        SpecProvenance: ValueProvenance.UserInput)));
            }
        }

        return new VehicleEngineeringProject(
            Schema: VehicleEngineeringProject.CurrentSchema,
            ProjectId: Guid.NewGuid().ToString("N")[..12],
            ProfileId: doc.ProfileId,
            VehicleId: Str(doc, "identity.json", "vehicleId", doc.ProfileId),
            DisplayName: doc.DisplayName,
            Manufacturer: Str(doc, "identity.json", "manufacturer"),
            Model: Str(doc, "identity.json", "model"),
            Revision: Str(doc, "identity.json", "revision", "1.0.0"),
            Description: Str(doc, "identity.json", "description"),
            Family: family,
            AxisConvention: "FLU",
            BodyReferenceNote: VehicleEngineeringProject.CanonicalFluNote,
            LengthM: Num(doc, "physical.json", "lengthM", 1.0),
            WidthM: Num(doc, "physical.json", "widthM", 0.5),
            HeightM: Num(doc, "physical.json", "heightM", 0.3),
            CollisionRadiusM: Num(doc, "physical.json", "collisionRadiusM", 0.6),
            MassMode: MassBreakdownMode.ProfileDeclaredUnbroken,
            DeclaredUnbrokenMassKg: Num(doc, "physical.json", "mass.massKg"),
            DeclaredUnbrokenCenterOfMassM: Vec(doc, "physical.json", "mass.centerOfMassM"),
            DeclaredUnbrokenInertiaKgM2: Vec(doc, "physical.json", "mass.inertiaKgM2"),
            Components: comps,
            Assumptions:
            [
                new("imported_unbroken", "İçe aktarılan kütle dağılımı", "Imported mass breakdown",
                    "Mevcut paketin tekil kütlesi korunur; bileşen kütleleri belirsiz olduğundan otomatik toplama yapılmaz.",
                    ValueProvenance.UserInput, EditableByUser: false)
            ],
            HasVisualMeshOnlyGeometry: doc.Read(VehiclePackageDocument.VisualFile) != null,
            VisualMeshNote: "Visual mesh never alters physics.",
            RuntimeValidationState: ValidationState.NotValidated,
            ValidatedFingerprint: null,
            ValidationHistory: []);
    }

    public static string Slug(string name)
    {
        string plain = new(name.Replace('ı', 'i').Replace('İ', 'i').Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        string slug = NotWord().Replace(plain.ToLowerInvariant(), "_").Trim('_');
        return slug.Length == 0 ? "vehicle" : char.IsAsciiDigit(slug[0]) ? "v_" + slug : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotWord();
}

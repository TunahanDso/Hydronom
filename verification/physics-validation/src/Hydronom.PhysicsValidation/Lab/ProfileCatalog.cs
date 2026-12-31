using System.Text.Json;

namespace Hydronom.PhysicsValidation;

public sealed record LabVec3(double X, double Y, double Z);

public sealed record LabProfile
{
    public required string Folder { get; init; }
    public required string Family { get; init; }
    public required string Medium { get; init; }
    public required double MassKg { get; init; }
    public required LabVec3 InertiaKgM2 { get; init; }
    public required LabVec3 CenterOfMassM { get; init; }
    public required bool BuoyancyEnabled { get; init; }
    public required double DisplacedVolumeM3 { get; init; }
    public required LabVec3 CenterOfBuoyancyM { get; init; }
    public required double FluidDensityKgM3 { get; init; }
    public required bool HydroEnabled { get; init; }
    public required bool EnableHydrodynamicDrag { get; init; }
    public required LabVec3 LinearDrag { get; init; }
    public required LabVec3 QuadraticDrag { get; init; }
    public required LabVec3 AngularLinearDrag { get; init; }
    public required LabVec3 AngularQuadraticDrag { get; init; }
    public required LabVec3 AddedMassKg { get; init; }
    public required double MaxSimulationSpeedMps { get; init; }
    public required double MaxSimulationAngularSpeedDegps { get; init; }
    public required bool EnableGravityFlag { get; init; }
    public required bool EnableBuoyancyFlag { get; init; }
    public required string ParameterSourceNote { get; init; }
    public required bool UsedSidecarHydrodynamics { get; init; }
    public required bool UsedSidecarBuoyancy { get; init; }

    public LabVec3 LiveLinearDrag => EnableHydrodynamicDrag && HydroEnabled ? LinearDrag : new LabVec3(0, 0, 0);
    public LabVec3 LiveQuadraticDrag => EnableHydrodynamicDrag && HydroEnabled ? QuadraticDrag : new LabVec3(0, 0, 0);
    public LabVec3 LiveAngularLinearDrag => EnableHydrodynamicDrag && HydroEnabled ? AngularLinearDrag : new LabVec3(0, 0, 0);
    public LabVec3 LiveAngularQuadraticDrag => EnableHydrodynamicDrag && HydroEnabled ? AngularQuadraticDrag : new LabVec3(0, 0, 0);
}

public static class ProfileCatalog
{
    public static readonly string[] ProfileFolders =
    {
        "hydronom_usv_mavera_2026",
        "hydronom_surface_mk1",
        "hydronom_uuv_main_2026",
        "hydronom_mini_rov_2026",
        "hydronom_ugv_arazi_ref",
        "hydronom_uav_quad_ref",
        "hydronom_vtol_demirag_2026",
        "hydronom_sailboat_yelkin_2026"
    };

    public static IReadOnlyList<LabProfile> LoadAll(string hydronomRoot)
    {
        var list = new List<LabProfile>();
        foreach (var folder in ProfileFolders)
            list.Add(Load(hydronomRoot, folder));
        return list;
    }

    public static LabProfile Load(string hydronomRoot, string folder)
    {
        string dir = Path.Combine(hydronomRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles", folder);
        using var physical = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "physical.json")));
        using var simulation = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "simulation.json")));
        var p = physical.RootElement;
        var s = simulation.RootElement;

        bool usedHydroSidecar = File.Exists(Path.Combine(dir, "hydrodynamics.json"));
        bool usedBuoySidecar = File.Exists(Path.Combine(dir, "buoyancy.json"));
        JsonDocument? hydroDoc = usedHydroSidecar ? JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "hydrodynamics.json"))) : null;
        JsonDocument? buoyDoc = usedBuoySidecar ? JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "buoyancy.json"))) : null;
        try
        {
            var hydro = usedHydroSidecar ? hydroDoc!.RootElement : p.GetProperty("hydrodynamics");
            var buoy = usedBuoySidecar ? buoyDoc!.RootElement : p.GetProperty("buoyancy");
            var mass = p.GetProperty("mass");
            string family = folder switch
            {
                "hydronom_usv_mavera_2026" => "Mavera USV",
                "hydronom_surface_mk1" => "Surface MK1",
                "hydronom_uuv_main_2026" => "Derun UUV",
                "hydronom_mini_rov_2026" => "Mini ROV",
                "hydronom_ugv_arazi_ref" => "ARAZI UGV",
                "hydronom_uav_quad_ref" => "Quad UAV",
                "hydronom_vtol_demirag_2026" => "Demirag VTOL",
                "hydronom_sailboat_yelkin_2026" => "Yelkin sailboat",
                _ => folder
            };

            return new LabProfile
            {
                Folder = folder,
                Family = family,
                Medium = s.GetProperty("medium").GetString() ?? "unknown",
                MassKg = mass.GetProperty("massKg").GetDouble(),
                InertiaKgM2 = ReadVec(mass.GetProperty("inertiaKgM2")),
                CenterOfMassM = ReadVec(mass.GetProperty("centerOfMassM")),
                BuoyancyEnabled = buoy.GetProperty("enabled").GetBoolean(),
                DisplacedVolumeM3 = buoy.GetProperty("displacedVolumeM3").GetDouble(),
                CenterOfBuoyancyM = ReadVec(buoy.GetProperty("centerOfBuoyancyM")),
                FluidDensityKgM3 = buoy.GetProperty("fluidDensityKgM3").GetDouble(),
                HydroEnabled = hydro.GetProperty("enabled").GetBoolean(),
                EnableHydrodynamicDrag = s.GetProperty("enableHydrodynamicDrag").GetBoolean(),
                LinearDrag = ReadVec(hydro.GetProperty("linearDrag")),
                QuadraticDrag = ReadVec(hydro.GetProperty("quadraticDrag")),
                AngularLinearDrag = ReadVec(hydro.GetProperty("angularLinearDrag")),
                AngularQuadraticDrag = ReadVec(hydro.GetProperty("angularQuadraticDrag")),
                AddedMassKg = new LabVec3(
                    hydro.GetProperty("addedMassSurgeKg").GetDouble(),
                    hydro.GetProperty("addedMassSwayKg").GetDouble(),
                    hydro.GetProperty("addedMassHeaveKg").GetDouble()),
                MaxSimulationSpeedMps = s.GetProperty("maxSimulationSpeedMps").GetDouble(),
                MaxSimulationAngularSpeedDegps = s.GetProperty("maxSimulationAngularSpeedDegps").GetDouble(),
                EnableGravityFlag = s.GetProperty("enableGravity").GetBoolean(),
                EnableBuoyancyFlag = s.GetProperty("enableBuoyancy").GetBoolean(),
                ParameterSourceNote = "Profile JSON values are design/assumption inputs, not laboratory measurements.",
                UsedSidecarHydrodynamics = usedHydroSidecar,
                UsedSidecarBuoyancy = usedBuoySidecar
            };
        }
        finally
        {
            hydroDoc?.Dispose();
            buoyDoc?.Dispose();
        }
    }

    private static LabVec3 ReadVec(JsonElement e)
        => new(e.GetProperty("x").GetDouble(), e.GetProperty("y").GetDouble(), e.GetProperty("z").GetDouble());
}

using Hydronom.Core.Domain;

namespace Hydronom.PhysicsValidation;

internal static class ExperimentFactory
{
    public static ExperimentRecord Make(
        LabContext ctx,
        string id,
        string titleTr,
        PlantKind plant,
        CheckKind check,
        string family,
        string analytic,
        string assumptions,
        string units,
        string expectedBehavior,
        string measuredResult,
        double? expected,
        double? measured,
        double tolerance,
        string toleranceJustification,
        string validity,
        Outcome outcome,
        string configuration,
        string? findings = null,
        string? notes = null)
    {
        double? abs = expected is double e && measured is double m && double.IsFinite(e) && double.IsFinite(m)
            ? ErrorMath.Abs(m, e)
            : null;
        double? rel = expected is double e2 && measured is double m2 ? ErrorMath.Rel(m2, e2) : null;
        return new ExperimentRecord
        {
            ExperimentId = id,
            TitleTr = titleTr,
            PlantLabel = Label(plant),
            Plant = plant,
            Check = check,
            VehicleFamily = family,
            AnalyticReference = analytic,
            Assumptions = assumptions,
            Units = units,
            ExpectedBehavior = expectedBehavior,
            MeasuredResult = measuredResult,
            ExpectedValue = expected,
            MeasuredValue = measured,
            AbsoluteError = abs,
            RelativeError = rel,
            Tolerance = tolerance,
            ToleranceJustification = toleranceJustification,
            ValidityRange = validity,
            Outcome = outcome,
            CommitUnderTest = ctx.Commit,
            Seed = ctx.Seed,
            Configuration = configuration,
            FindingIds = findings,
            Notes = notes
        };
    }

    public static string Label(PlantKind plant) => plant switch
    {
        PlantKind.LiveCoreIntegrator => "LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced",
        PlantKind.LiveFamilyPhysics => "LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)",
        PlantKind.LiveRuntimeSequence => "LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)",
        PlantKind.LiveVehiclePlant => "LIVE vehicle plant (VehiclePlant, the body that the Runtime steps)",
        PlantKind.SimulationLibrary => "Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)",
        _ => plant.ToString()
    };

    public static VehicleState Rest(double z = 0.0, Orientation? orientation = null, Vec3? vel = null, Vec3? omegaDeg = null)
        => new(
            new Vec3(0, 0, z),
            orientation ?? Orientation.Zero,
            vel ?? Vec3.Zero,
            omegaDeg ?? Vec3.Zero,
            Vec3.Zero,
            Vec3.Zero);
}

public sealed class LabContext
{
    public required string HydronomRoot { get; init; }
    public required string Commit { get; init; }
    public required int Seed { get; init; }
    public required IReadOnlyList<LabProfile> Profiles { get; init; }

    public LabProfile Family(string folder) => Profiles.First(p => p.Folder == folder);
    public LabProfile Derun => Family("hydronom_uuv_main_2026");
    public LabProfile Mavera => Family("hydronom_usv_mavera_2026");
    public LabProfile Arazi => Family("hydronom_ugv_arazi_ref");
    public LabProfile Quad => Family("hydronom_uav_quad_ref");
    public LabProfile Demirag => Family("hydronom_vtol_demirag_2026");
    public LabProfile Yelkin => Family("hydronom_sailboat_yelkin_2026");
    public LabProfile MiniRov => Family("hydronom_mini_rov_2026");
    public LabProfile Mk1 => Family("hydronom_surface_mk1");
}

using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles;

namespace Hydronom.Simulation.Validation;

public enum PhysicalParameterProvenance
{
    UnverifiedRepresentativeOrAssumed = 0,
    CadOrDesignDerived = 1,
    ExperimentallyVerifiedWithCitation = 2
}

public sealed record PhysicalParameterMetadata(
    string Name,
    double Value,
    string Unit,
    string Source,
    string? EvidenceReference,
    double Confidence,
    double RelativeUncertainty,
    PhysicalParameterProvenance ValidationStatus);

public sealed record VehicleProfilePhysicsAuditItem(
    string ProfileId,
    string VehicleId,
    string PlatformKind,
    string Medium,
    double MassKg,
    bool InertiaTriangleInequalitySatisfied,
    double? BuoyancyToWeightRatio,
    double? CobAboveComMeters,
    bool HasAddedMass,
    double? AerialHoverThrustToWeightRatio,
    PhysicalParameterProvenance ParameterProvenance,
    bool ExperimentallyValidated,
    IReadOnlyList<string> Findings,
    IReadOnlyList<PhysicalParameterMetadata>? Parameters = null);

/// <summary>
/// Independent physics &amp; parameter provenance auditor for shipped Hydronom vehicle profiles (P1).
/// Strictly distinguishes experimentally cited parameters from CAD-derived or unverified representative values
/// and verifies physical invariants (inertia triangle inequality, buoyancy equilibrium, CoB–CoM stability,
/// hover thrust-to-weight ratio, and coordinate convention hygiene).
/// </summary>
public static class VehicleProfilePhysicsAuditor
{
    public const double StandardGravityMps2 = 9.80665;

    public static VehicleProfilePhysicsAuditItem AuditProfile(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var findings = new List<string>();

        double m = profile.Physical.Mass.MassKg;
        var inertia = profile.Physical.Mass.InertiaKgM2;
        bool triOk =
            inertia.X > 0.0 && inertia.Y > 0.0 && inertia.Z > 0.0 &&
            (inertia.X + inertia.Y >= inertia.Z - 1e-9) &&
            (inertia.Y + inertia.Z >= inertia.X - 1e-9) &&
            (inertia.Z + inertia.X >= inertia.Y - 1e-9);
        if (!triOk)
            findings.Add($"INERTIA_TRIANGLE_VIOLATION: I=({inertia.X:F4},{inertia.Y:F4},{inertia.Z:F4}) kg*m^2.");

        double? buoyRatio = null;
        double? cobAboveCom = null;
        bool hasAddedMass =
            profile.Physical.Hydrodynamics.AddedMassSurgeKg > 0.0 ||
            profile.Physical.Hydrodynamics.AddedMassSwayKg > 0.0 ||
            profile.Physical.Hydrodynamics.AddedMassHeaveKg > 0.0;

        if (profile.Simulation.Medium is SimMediumKind.SurfaceWater or SimMediumKind.Underwater)
        {
            if (profile.Physical.Buoyancy.Enabled && profile.Physical.Buoyancy.DisplacedVolumeM3 > 0.0)
            {
                double rho = profile.Physical.Buoyancy.FluidDensityKgM3;
                buoyRatio = (rho * profile.Physical.Buoyancy.DisplacedVolumeM3) / m;
                cobAboveCom = profile.Physical.Buoyancy.CenterOfBuoyancyM.Z - profile.Physical.Mass.CenterOfMassM.Z;

                if (cobAboveCom <= 0.0)
                    findings.Add($"HYDROSTATIC_INSTABILITY_RISK: CoB.Z - CoM.Z = {cobAboveCom:F4} m <= 0 (no passive roll/pitch righting moment).");

                if (profile.Simulation.Medium == SimMediumKind.SurfaceWater && buoyRatio < 0.95)
                    findings.Add($"SURFACE_BUOYANCY_DEFICIT: rho*V/m = {buoyRatio:F4} < 0.95 (vessel would sink).");
                if (profile.Simulation.Medium == SimMediumKind.Underwater && (buoyRatio < 0.85 || buoyRatio > 1.15))
                    findings.Add($"UNDERWATER_BUOYANCY_IMBALANCE: rho*V/m = {buoyRatio:F4} outside [0.85, 1.15].");
            }
            else
            {
                findings.Add("BUOYANCY_DISABLED_IN_WATER_MEDIUM");
            }

            if (!hasAddedMass)
                findings.Add("ADDED_MASS_UNSPECIFIED_IN_WATER_MEDIUM");
        }

        double? hoverTwr = null;
        if (profile.Simulation.Medium == SimMediumKind.Air)
        {
            double maxVerticalThrustN = profile.Actuation.ActiveThrusters
                .Where(t => t.NormalizedDirection.Z > 0.5)
                .Sum(t => t.MaxForwardThrustN * t.NormalizedDirection.Z);
            hoverTwr = maxVerticalThrustN / (m * StandardGravityMps2);
            if (hoverTwr < 1.2)
                findings.Add($"LOW_HOVER_THRUST_TO_WEIGHT: TWR={hoverTwr:F2} < 1.20.");
        }

        // Coordinate convention audit: flag any legacy left-handed tag in physical or control frame
        if (profile.Physical.Tags.TryGetValue("coordinateFrame", out var legacyFrame) &&
            legacyFrame.Contains("y_right", StringComparison.OrdinalIgnoreCase) &&
            legacyFrame.Contains("z_up", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"LEGACY_LEFT_HANDED_TAG: physical.tags.coordinateFrame='{legacyFrame}' (Hydronom runtime uses right-handed FLU +X fwd, +Y left, +Z up).");
        }

        // Physical geometry consistency check under right-handed FLU (+X fwd, +Y left, +Z up):
        // Port/left thrusters MUST have y > 0; starboard/right thrusters MUST have y < 0.
        foreach (var t in profile.Actuation.ActiveThrusters)
        {
            if (!t.Tags.TryGetValue("side", out var side) || string.IsNullOrWhiteSpace(side))
                continue;
            string s = side.Trim().ToLowerInvariant();
            if (s is "left" or "port" && t.PositionM.Y <= 0.0)
                findings.Add($"LEFT_HANDED_THRUSTER_GEOMETRY: '{t.Id}' tagged side='{side}' has Y={t.PositionM.Y:F3}m <= 0 (expected Y > 0 in right-handed FLU).");
            if (s is "right" or "starboard" && t.PositionM.Y >= 0.0)
                findings.Add($"LEFT_HANDED_THRUSTER_GEOMETRY: '{t.Id}' tagged side='{side}' has Y={t.PositionM.Y:F3}m >= 0 (expected Y < 0 in right-handed FLU).");
        }

        // Strict provenance evaluation: NEVER treat unreferenced, representative, or assumed parameters as experimentally validated!
        var provenance = EvaluateProvenance(profile, findings);
        var parameterMetadata = BuildParameterMetadata(profile, provenance);

        return new VehicleProfilePhysicsAuditItem(
            ProfileId: profile.Identity.ProfileId,
            VehicleId: profile.Identity.VehicleId,
            PlatformKind: profile.Manifest.PlatformKind.ToString(),
            Medium: profile.Simulation.Medium.ToString(),
            MassKg: m,
            InertiaTriangleInequalitySatisfied: triOk,
            BuoyancyToWeightRatio: buoyRatio,
            CobAboveComMeters: cobAboveCom,
            HasAddedMass: hasAddedMass,
            AerialHoverThrustToWeightRatio: hoverTwr,
            ParameterProvenance: provenance,
            ExperimentallyValidated: provenance == PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation,
            Findings: findings,
            Parameters: parameterMetadata);
    }

    private static IReadOnlyList<PhysicalParameterMetadata> BuildParameterMetadata(
        VehicleProfile profile,
        PhysicalParameterProvenance overallProvenance)
    {
        var tags = profile.Physical.Tags;
        tags.TryGetValue("massSource", out var massSource);
        tags.TryGetValue("dragSource", out var dragSource);
        tags.TryGetValue("experimentalEvidenceRef", out var expRef);
        string? evidence = string.IsNullOrWhiteSpace(expRef) ? null : expRef.Trim();

        var massStatus = evidence is not null
            ? PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation
            : (string.Equals(massSource, "Cad", StringComparison.OrdinalIgnoreCase)
                ? PhysicalParameterProvenance.CadOrDesignDerived
                : PhysicalParameterProvenance.UnverifiedRepresentativeOrAssumed);
        double massConf = massStatus switch
        {
            PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation => 0.95,
            PhysicalParameterProvenance.CadOrDesignDerived => 0.65,
            _ => 0.30
        };
        double massUnc = massStatus switch
        {
            PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation => 0.02,
            PhysicalParameterProvenance.CadOrDesignDerived => 0.10,
            _ => 0.25
        };

        var dragStatus = evidence is not null
            ? PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation
            : PhysicalParameterProvenance.UnverifiedRepresentativeOrAssumed;
        double dragConf = evidence is not null ? 0.90 : 0.25;
        double dragUnc = evidence is not null ? 0.05 : 0.40;

        string mSrc = string.IsNullOrWhiteSpace(massSource) ? "representative_unspecified" : massSource.Trim();
        string dSrc = string.IsNullOrWhiteSpace(dragSource) ? "representative_unspecified" : dragSource.Trim();

        var list = new List<PhysicalParameterMetadata>
        {
            new("mass.massKg", profile.Physical.Mass.MassKg, "kg", mSrc, evidence, massConf, massUnc, massStatus),
            new("mass.centerOfMassM.z", profile.Physical.Mass.CenterOfMassM.Z, "m", mSrc, evidence, massConf, massUnc, massStatus),
            new("mass.inertiaKgM2.x", profile.Physical.Mass.InertiaKgM2.X, "kg*m^2", mSrc, evidence, massConf, massUnc * 1.5, massStatus),
            new("mass.inertiaKgM2.y", profile.Physical.Mass.InertiaKgM2.Y, "kg*m^2", mSrc, evidence, massConf, massUnc * 1.5, massStatus),
            new("mass.inertiaKgM2.z", profile.Physical.Mass.InertiaKgM2.Z, "kg*m^2", mSrc, evidence, massConf, massUnc * 1.5, massStatus)
        };

        if (profile.Physical.Buoyancy.Enabled)
        {
            list.Add(new("buoyancy.displacedVolumeM3", profile.Physical.Buoyancy.DisplacedVolumeM3, "m^3", mSrc, evidence, massConf, massUnc, massStatus));
            list.Add(new("buoyancy.centerOfBuoyancyM.z", profile.Physical.Buoyancy.CenterOfBuoyancyM.Z, "m", mSrc, evidence, massConf, massUnc, massStatus));
            list.Add(new("buoyancy.fluidDensityKgM3", profile.Physical.Buoyancy.FluidDensityKgM3, "kg/m^3", "standard_water_reference", evidence, 0.90, 0.01, overallProvenance));
        }

        if (profile.Physical.Hydrodynamics.Enabled)
        {
            list.Add(new("hydrodynamics.linearDrag.x", profile.Physical.Hydrodynamics.LinearDrag.X, "N/(m/s)", dSrc, evidence, dragConf, dragUnc, dragStatus));
            list.Add(new("hydrodynamics.quadraticDrag.x", profile.Physical.Hydrodynamics.QuadraticDrag.X, "N/(m/s)^2", dSrc, evidence, dragConf, dragUnc, dragStatus));
            list.Add(new("hydrodynamics.addedMassSurgeKg", profile.Physical.Hydrodynamics.AddedMassSurgeKg, "kg", dSrc, evidence, dragConf, dragUnc, dragStatus));
        }

        return list;
    }

    private static PhysicalParameterProvenance EvaluateProvenance(VehicleProfile profile, List<string> findings)
    {
        var tags = profile.Physical.Tags;
        tags.TryGetValue("massSource", out var massSource);
        tags.TryGetValue("dragSource", out var dragSource);
        tags.TryGetValue("aeroDataSource", out var aeroSource);
        tags.TryGetValue("experimentalEvidenceRef", out var expRef);

        if (!string.IsNullOrWhiteSpace(expRef))
            return PhysicalParameterProvenance.ExperimentallyVerifiedWithCitation;

        if (!string.IsNullOrWhiteSpace(aeroSource))
            findings.Add($"UNVERIFIED_AERO_CITATION: aeroDataSource='{aeroSource}' has no linked experimental dataset/evidence reference; not experimentally validated.");

        if (!string.IsNullOrWhiteSpace(dragSource) &&
            dragSource.Contains("Assumption", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"ASSUMED_DRAG_PARAMETERS: dragSource='{dragSource}' (not experimentally validated).");
        }

        if (string.Equals(massSource, "Cad", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add("PARTIAL_PROVENANCE: massSource='Cad' while hydrodynamic drag/added-mass lack experimental verification.");
            return PhysicalParameterProvenance.CadOrDesignDerived;
        }

        findings.Add($"UNVERIFIED_PARAMETERS: massSource='{massSource ?? "unspecified"}', dragSource='{dragSource ?? "unspecified"}' (representative/assumed; not experimentally validated).");
        return PhysicalParameterProvenance.UnverifiedRepresentativeOrAssumed;
    }
}

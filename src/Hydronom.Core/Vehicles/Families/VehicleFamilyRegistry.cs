using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hydronom.Core.Control;
using Hydronom.Core.Simulation.Environment;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.Core.Vehicles.Families;

public enum VehicleDomainFamily
{
    SurfaceVessel = 0,
    UnderwaterVehicle = 1,
    GroundVehicle = 2,
    VtolAerialVehicle = 3,
    AutonomousSailboat = 4
}

public sealed record PlatformPhysicsPluginDescriptor(
    VehicleDomainFamily Family,
    string PluginId,
    string PhysicsModelId,
    bool RequiresWaterField,
    bool RequiresTerrainField,
    bool RequiresWindField,
    bool SupportsFlightModeTransition,
    bool SupportsSailTackLogic);

public sealed record GuidanceOwnershipBinding(
    VehicleDomainFamily Family,
    string HighLevelRouteOwner,
    string LocalTargetTrackingOwner,
    string PhysicsPluginId,
    MotionAxisMask SupportedAxes,
    MotionAxisMask UnsupportedAxes,
    string GuidanceStrategy);

/// <summary>
/// Capability-driven platform family registry separating high-level Hydronom route guidance ownership
/// from HydRust local target tracking ownership and registering per-family physics plugins without
/// any vehicle-name branching (HYD-P08).
/// </summary>
public sealed class VehicleFamilyPluginRegistry
{
    private const MotionAxisMask AllMotionAxes =
        MotionAxisMask.SurgeForward | MotionAxisMask.SurgeReverse |
        MotionAxisMask.Sway | MotionAxisMask.Heave | MotionAxisMask.Yaw;

    private readonly Dictionary<VehicleDomainFamily, PlatformPhysicsPluginDescriptor> _plugins = new();

    public void RegisterPlugin(PlatformPhysicsPluginDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.PluginId))
            throw new ArgumentException("PluginId is required.", nameof(descriptor));
        if (string.IsNullOrWhiteSpace(descriptor.PhysicsModelId))
            throw new ArgumentException("PhysicsModelId is required.", nameof(descriptor));
        if (!_plugins.TryAdd(descriptor.Family, descriptor))
            throw new InvalidOperationException($"Physics plugin already registered for family '{descriptor.Family}'.");
    }

    public static VehicleFamilyPluginRegistry CreateDefault()
    {
        var reg = new VehicleFamilyPluginRegistry();
        reg.RegisterPlugin(new PlatformPhysicsPluginDescriptor(
            VehicleDomainFamily.SurfaceVessel, "plugin.physics.marine_surface", "surface_hydrodynamics_6dof",
            RequiresWaterField: true, RequiresTerrainField: false, RequiresWindField: true,
            SupportsFlightModeTransition: false, SupportsSailTackLogic: false));
        reg.RegisterPlugin(new PlatformPhysicsPluginDescriptor(
            VehicleDomainFamily.UnderwaterVehicle, "plugin.physics.marine_underwater", "underwater_hydrodynamics_6dof",
            RequiresWaterField: true, RequiresTerrainField: false, RequiresWindField: false,
            SupportsFlightModeTransition: false, SupportsSailTackLogic: false));
        reg.RegisterPlugin(new PlatformPhysicsPluginDescriptor(
            VehicleDomainFamily.GroundVehicle, "plugin.physics.ground_terrain", "ground_ugv_terrain_6dof_v1",
            RequiresWaterField: false, RequiresTerrainField: true, RequiresWindField: false,
            SupportsFlightModeTransition: false, SupportsSailTackLogic: false));
        reg.RegisterPlugin(new PlatformPhysicsPluginDescriptor(
            VehicleDomainFamily.VtolAerialVehicle, "plugin.physics.aerial_vtol", "aerial_vtol_hybrid_6dof_v1",
            RequiresWaterField: false, RequiresTerrainField: true, RequiresWindField: true,
            SupportsFlightModeTransition: true, SupportsSailTackLogic: false));
        reg.RegisterPlugin(new PlatformPhysicsPluginDescriptor(
            VehicleDomainFamily.AutonomousSailboat, "plugin.physics.wind_sailboat", "marine_sailboat_polar_6dof_v1",
            RequiresWaterField: true, RequiresTerrainField: false, RequiresWindField: true,
            SupportsFlightModeTransition: false, SupportsSailTackLogic: true));
        return reg;
    }

    public PlatformPhysicsPluginDescriptor GetPlugin(VehicleDomainFamily family)
    {
        if (!_plugins.TryGetValue(family, out var descriptor))
            throw new KeyNotFoundException($"No physics plugin registered for domain family '{family}'.");
        return descriptor;
    }

    /// <summary>
    /// Classifies domain family purely from structural platform kind, medium, and physical tags — NEVER from vehicle names.
    /// </summary>
    public static VehicleDomainFamily ClassifyFamily(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        VehicleProfileValidator.ValidateAndThrow(profile);

        if (profile.Manifest.PlatformKind == VehiclePlatformKind.SurfaceVessel &&
            (profile.Simulation.PhysicsModel.Contains("sail", StringComparison.OrdinalIgnoreCase) ||
             (profile.Manifest.Tags.TryGetValue("propulsionMode", out var pm) && string.Equals(pm, "wind_sail", StringComparison.OrdinalIgnoreCase))))
        {
            return VehicleDomainFamily.AutonomousSailboat;
        }

        return profile.Manifest.PlatformKind switch
        {
            VehiclePlatformKind.SurfaceVessel => VehicleDomainFamily.SurfaceVessel,
            VehiclePlatformKind.UnderwaterVehicle or VehiclePlatformKind.MiniRov => VehicleDomainFamily.UnderwaterVehicle,
            VehiclePlatformKind.GroundVehicle => VehicleDomainFamily.GroundVehicle,
            VehiclePlatformKind.AerialVehicle => VehicleDomainFamily.VtolAerialVehicle,
            _ => profile.Simulation.Medium switch
            {
                SimMediumKind.SurfaceWater => VehicleDomainFamily.SurfaceVessel,
                SimMediumKind.Underwater => VehicleDomainFamily.UnderwaterVehicle,
                SimMediumKind.Ground or SimMediumKind.Indoor => VehicleDomainFamily.GroundVehicle,
                SimMediumKind.Air => VehicleDomainFamily.VtolAerialVehicle,
                _ => throw new NotSupportedException($"Unsupported platform kind '{profile.Manifest.PlatformKind}' / medium '{profile.Simulation.Medium}'.")
            }
        };
    }

    /// <summary>
    /// Binds guidance strategy and ownership purely from profile capabilities.
    /// High-level route ownership always remains with Hydronom; local target tracking remains with HydRust.
    /// </summary>
    public GuidanceOwnershipBinding BindGuidanceAndPhysics(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var family = ClassifyFamily(profile);
        var plugin = GetPlugin(family);

        var cap = VehicleCapabilityProfileFactory.FromVehicleProfile(profile);
        var capView = VehicleProfileViewProjector.ProjectCapabilityView(profile);
        var supported = CapabilityMotionTargetSelector.ProjectSupportedAxes(cap, capView.CanGenerateVerticalForce);
        var unsupported = AllMotionAxes & ~supported;

        string strategy = family switch
        {
            VehicleDomainFamily.AutonomousSailboat => "WindPolarNoGoTackGuidance",
            VehicleDomainFamily.VtolAerialVehicle => "HoverTransitionCruise3DGuidance",
            VehicleDomainFamily.GroundVehicle => cap.HasReverseAuthority ? "TerrainDifferentialOrAckermannGuidance" : "ForwardOnlyTerrainGuidance",
            VehicleDomainFamily.UnderwaterVehicle => supported.HasFlag(MotionAxisMask.Sway) && supported.HasFlag(MotionAxisMask.Heave)
                ? "Holonomic6DofUnderwaterGuidance"
                : "UnderactuatedDepthHeadingGuidance",
            _ => supported.HasFlag(MotionAxisMask.Sway)
                ? "HolonomicSurfaceGuidance"
                : "UnderactuatedDifferentialSurfaceGuidance"
        };

        return new GuidanceOwnershipBinding(
            Family: family,
            HighLevelRouteOwner: "Hydronom.Autonomy",
            LocalTargetTrackingOwner: "HydRust.LocalTracker",
            PhysicsPluginId: plugin.PluginId,
            SupportedAxes: supported,
            UnsupportedAxes: unsupported,
            GuidanceStrategy: strategy);
    }

    public string ExportCapabilityControllerMatrix(IEnumerable<VehicleProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| Profile | Family | Route Owner | Local Tracker | Physics Plugin | Guidance | Supported Axes | Unsupported Axes |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var p in profiles.OrderBy(x => x.ProfileId, StringComparer.Ordinal))
        {
            var b = BindGuidanceAndPhysics(p);
            sb.AppendLine($"| `{p.ProfileId}` | {b.Family} | {b.HighLevelRouteOwner} | {b.LocalTargetTrackingOwner} | `{b.PhysicsPluginId}` | {b.GuidanceStrategy} | `{b.SupportedAxes}` | `{b.UnsupportedAxes}` |");
        }
        return sb.ToString();
    }
}

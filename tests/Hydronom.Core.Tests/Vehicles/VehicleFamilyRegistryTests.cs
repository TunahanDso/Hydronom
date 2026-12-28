using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Families;
using Xunit;

namespace Hydronom.Core.Tests.Vehicles;

public sealed class VehicleFamilyRegistryTests
{
    private static string FindProfilesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    [Fact]
    public void HydP08_RegistryBindsDistinctFamiliesByCapabilities_SeparatesRouteAndLocalOwners_AndExposesUnsupportedAxes()
    {
        var registry = VehicleFamilyPluginRegistry.CreateDefault();
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(FindProfilesRoot(), failOnInvalid: true);

        var usv = profiles.Single(p => p.ProfileId == "hydronom_surface_mk1");
        var uuv = profiles.Single(p => p.ProfileId == "hydronom_uuv_main_2026");
        var ugv = profiles.Single(p => p.ProfileId == "hydronom_ugv_arazi_ref");
        var uav = profiles.Single(p => p.ProfileId == "hydronom_uav_quad_ref");

        var usvBinding = registry.BindGuidanceAndPhysics(usv);
        var uuvBinding = registry.BindGuidanceAndPhysics(uuv);
        var ugvBinding = registry.BindGuidanceAndPhysics(ugv);
        var uavBinding = registry.BindGuidanceAndPhysics(uav);

        // Distinct families, distinct physics plugins, distinct guidance strategies
        Assert.Equal(VehicleDomainFamily.SurfaceVessel, usvBinding.Family);
        Assert.Equal(VehicleDomainFamily.UnderwaterVehicle, uuvBinding.Family);
        Assert.Equal(VehicleDomainFamily.GroundVehicle, ugvBinding.Family);
        Assert.Equal(VehicleDomainFamily.VtolAerialVehicle, uavBinding.Family);
        Assert.NotEqual(usvBinding.GuidanceStrategy, uuvBinding.GuidanceStrategy);
        Assert.NotEqual(usvBinding.PhysicsPluginId, ugvBinding.PhysicsPluginId);

        // Route owner vs local tracker owner strictly separated
        foreach (var b in new[] { usvBinding, uuvBinding, ugvBinding, uavBinding })
        {
            Assert.Equal("Hydronom.Autonomy", b.HighLevelRouteOwner);
            Assert.Equal("HydRust.LocalTracker", b.LocalTargetTrackingOwner);
        }

        // Unsupported axes are explicitly surfaced (never hidden!)
        Assert.True(usvBinding.UnsupportedAxes.HasFlag(MotionAxisMask.Heave));
        Assert.True(usvBinding.UnsupportedAxes.HasFlag(MotionAxisMask.Sway));
        Assert.True(usvBinding.UnsupportedAxes.HasFlag(MotionAxisMask.SurgeReverse));
        Assert.True(uuvBinding.SupportedAxes.HasFlag(MotionAxisMask.Heave));
        Assert.True(uuvBinding.SupportedAxes.HasFlag(MotionAxisMask.Sway));
        Assert.True(ugvBinding.UnsupportedAxes.HasFlag(MotionAxisMask.Heave));
        Assert.True(uavBinding.SupportedAxes.HasFlag(MotionAxisMask.Heave));

        string matrix = registry.ExportCapabilityControllerMatrix(profiles);
        Assert.Contains("plugin.physics.marine_surface", matrix);
        Assert.Contains("plugin.physics.ground_terrain", matrix);
        Assert.Contains("plugin.physics.aerial_vtol", matrix);
    }
}

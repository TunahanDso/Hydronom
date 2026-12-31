using Hydronom.Core.Control;
using Hydronom.Core.Vehicles;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// What each shipped profile can be asked to do, from its sensors and forces alone. The gate, the SIL report and Studio share this answer.
/// </summary>
public sealed class MissionCapabilityTests
{
    private static readonly IReadOnlyDictionary<string, VehicleProfile> Profiles = Load();

    [Theory]
    // A quadrotor without a modelled yaw moment climbs and holds, but has no force to go anywhere in the plane.
    [InlineData("hydronom_uav_quad_ref", MissionObjectiveKind.DepthHold, "")]
    [InlineData("hydronom_uav_quad_ref", MissionObjectiveKind.ThreeDimensionalWaypoint, "HorizontalPosition:control Heading:control")]
    // Without satellite position or a velocity log the UUV must refuse a point in space. It is not a matter of its thrusters.
    [InlineData("hydronom_uuv_main_2026", MissionObjectiveKind.ThreeDimensionalWaypoint, "HorizontalPosition:sensor")]
    [InlineData("hydronom_uuv_main_2026", MissionObjectiveKind.DepthHold, "")]
    [InlineData("hydronom_uuv_main_2026", MissionObjectiveKind.HeadingHold, "")]
    // The sailing boat reaches points with sail and rudder but cannot stay at one.
    [InlineData("hydronom_sailboat_yelkin_2026", MissionObjectiveKind.GlobalWaypoint, "")]
    [InlineData("hydronom_sailboat_yelkin_2026", MissionObjectiveKind.HoldStation, "StationKeeping:control")]
    [InlineData("hydronom_vtol_demirag_2026", MissionObjectiveKind.DepthHold, "")]
    [InlineData("hydronom_usv_mavera_2026", MissionObjectiveKind.HoldStation, "")]
    public void Gaps_NameTheMissingSensorOrForce(string profileId, MissionObjectiveKind objective, string expected)
    {
        var gaps = MissionObservabilityGate.CapabilityGaps(MissionObservabilityRequirement.ForObjective(objective),
            PlatformCapabilityEvaluator.EvaluateStatic(Profiles[profileId]));
        Assert.Equal(expected, string.Join(" ", gaps.Select(g => $"{g.Axis}:{(g.Observation ? "sensor" : "control")}")));
        Assert.All(gaps, g => Assert.StartsWith("PROFILE_CAPABILITY_MISSING:" + g.Axis, g.Code));
    }

    [Fact]
    public void Gaps_DoNotDependOnTheName()
    {
        var quad = Profiles["hydronom_uav_quad_ref"];
        var renamed = quad with { Identity = quad.Identity with { ProfileId = "a_boat", VehicleId = "a-boat", DisplayName = "Boat" } };
        foreach (var objective in Enum.GetValues<MissionObjectiveKind>())
        {
            var requirement = MissionObservabilityRequirement.ForObjective(objective);
            Assert.Equal(MissionObservabilityGate.CapabilityGaps(requirement, PlatformCapabilityEvaluator.EvaluateStatic(quad)),
                MissionObservabilityGate.CapabilityGaps(requirement, PlatformCapabilityEvaluator.EvaluateStatic(renamed)));
        }
    }

    private static Dictionary<string, VehicleProfile> Load()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Hydronom.sln"))) root = root.Parent;
        return new VehicleProfileJsonLoader().LoadProfilesFromRoot(Path.Combine(root!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"), failOnInvalid: true)
            .ToDictionary(p => p.Identity.ProfileId);
    }
}

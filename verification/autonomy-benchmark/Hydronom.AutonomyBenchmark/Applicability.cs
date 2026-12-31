namespace Hydronom.AutonomyBenchmark;

public static class Applicability
{
    public const double SafetyMarginM = 1.0;

    public static bool IsApplicable(ScenarioDefinition scenario, VehicleCapability vehicle, out string reason)
    {
        foreach (var required in scenario.RequiredCapabilities)
        {
            if (!vehicle.Capabilities.Contains(required))
            {
                reason = $"Profile {vehicle.ProfileId} lacks capability '{required}'.";
                return false;
            }
        }

        if (scenario.AnyCapabilities.Count > 0 &&
            !scenario.AnyCapabilities.Any(c => vehicle.Capabilities.Contains(c)))
        {
            reason = $"Profile {vehicle.ProfileId} matches none of [{string.Join(", ", scenario.AnyCapabilities)}].";
            return false;
        }

        foreach (var excluded in scenario.ExcludedCapabilities)
        {
            if (vehicle.Capabilities.Contains(excluded))
            {
                reason = $"Profile {vehicle.ProfileId} has excluded capability '{excluded}'.";
                return false;
            }
        }

        if (scenario.ChannelInnerWidthM is { } width)
        {
            double needed = 2.0 * (vehicle.CollisionRadiusM + SafetyMarginM);
            if (width + 1e-9 < needed)
            {
                reason = $"Channel inner width {width:F2} m cannot give {SafetyMarginM:F1} m clearance for hull {vehicle.CollisionRadiusM:F2} m (needs {needed:F2} m).";
                return false;
            }
        }

        if (scenario.Family == 17 && vehicle.IsAerial && scenario.AerialWaypoints is { Count: > 0 })
        {
            reason = "applicable";
            return true;
        }

        reason = "applicable";
        return true;
    }

    public static IReadOnlyList<VehicleCapability> Select(ScenarioDefinition scenario, IEnumerable<VehicleCapability> vehicles)
    {
        return vehicles.Where(v => IsApplicable(scenario, v, out _)).ToList();
    }
}

using Microsoft.Extensions.Configuration;

namespace Hydronom.Runtime.Vehicles;

/// <summary>Shared startup identity for scenario, control and diagnostic telemetry.</summary>
public static class RuntimeVehicleIdentity
{
    public const string DefaultVehicleId = "hydronom-main";

    public static string Resolve(IConfiguration config, ActiveVehicleContext? activeVehicle)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (activeVehicle?.HasProfile == true && !string.IsNullOrWhiteSpace(activeVehicle.VehicleId))
            return activeVehicle.VehicleId.Trim();

        foreach (var key in new[] { "ScenarioRuntime:VehicleId", "Runtime:TelemetrySummary:VehicleId" })
        {
            var value = config[key];
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return DefaultVehicleId;
    }
}

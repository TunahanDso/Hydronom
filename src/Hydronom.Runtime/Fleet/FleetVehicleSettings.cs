namespace Hydronom.Runtime.Fleet;

/// <summary>Shares that the plan of a vehicle and its control have to agree on.</summary>
public static class FleetVehicleSettings
{
    /// <summary>Speed of an aircraft that hurries home for its battery, as a share of its cruise. The limit of its data sheet lies far above.</summary>
    public const double HurryShare = 1.4;
}

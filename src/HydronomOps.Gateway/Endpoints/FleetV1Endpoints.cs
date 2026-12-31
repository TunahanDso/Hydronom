using Hydronom.Contracts;
using HydronomOps.Gateway.Services.State;

namespace HydronomOps.Gateway.Endpoints;

/// <summary>Reading access to a joint operation. The rules of the other reading endpoints for identity and TLS hold here too.</summary>
public static class FleetV1Endpoints
{
    public static IEndpointRouteBuilder MapFleetV1(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(FleetStatusV1.Path, (GatewayFleetStore store, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(store.View(DateTimeOffset.UtcNow));
        });
        endpoints.MapGet(FleetStatusV1.Path + "/vehicles/{id}", (string id, GatewayFleetStore store, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return store.View(DateTimeOffset.UtcNow).Status?.Vehicles.FirstOrDefault(v => v.Id == id) is { } vehicle ? Results.Ok(vehicle) : Results.NotFound(new { error = "UNKNOWN_VEHICLE" });
        });
        return endpoints;
    }
}

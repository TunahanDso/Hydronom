using Hydronom.Contracts;
using HydronomOps.Gateway.Domain;
using HydronomOps.Gateway.Services.State;

namespace HydronomOps.Gateway.Endpoints;

public static class RuntimeStatusV1Endpoints
{
    public static IEndpointRouteBuilder MapRuntimeStatusV1(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(RuntimeStatusV1.Path, (IGatewayStateStore store, HttpContext http) =>
        {
            // Do not cache operations observations.
            http.Response.Headers.CacheControl = "no-store";
            var state = store.GetCurrent();
            return Results.Ok(Project(state, DateTimeOffset.UtcNow));
        });
        return endpoints;
    }

    public static RuntimeStatusV1 Project(VehicleAggregateState state, DateTimeOffset observedUtc)
    {
        var sensorTime = state.LastSensorStateSource == "runtime-telemetry-summary" &&
                         state.RuntimeSensorState is not null
            ? Utc(state.LastSensorStateUtc) : null;

        return new RuntimeStatusV1
        {
            SchemaVersion = RuntimeStatusV1.Version,
            ObservedUtc = observedUtc,
            RuntimeConnected = state.RuntimeConnected,
            LastIngressUtc = Utc(state.LastRuntimeIngressUtc),
            LastVehicleTelemetryUtc = Utc(state.LastVehicleTelemetryUtc),
            ObservedVehicleId = state.LastVehicleTelemetryUtc.HasValue ? state.VehicleTelemetry?.VehicleId : null,
            ReceivedMessages = state.TotalMessagesReceived,
            RuntimeSensorHealthy = sensorTime.HasValue ? state.RuntimeSensorState!.IsHealthy : null,
            LastRuntimeSensorObservationUtc = sensorTime
        };
    }

    private static DateTimeOffset? Utc(DateTime? value) =>
        value is { } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null;
}

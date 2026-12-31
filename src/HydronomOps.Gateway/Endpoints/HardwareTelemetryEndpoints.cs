using System;
using Hydronom.Contracts;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Endpoints;

/// <summary>
/// P10.2 Section 10: Read-only Gateway hardware sensor &amp; communication link telemetry endpoints
/// for Studio Ops and Web Ops clients, plus authenticated Runtime ingestion endpoint.
/// </summary>
public static class HardwareTelemetryEndpoints
{
    public const string BasePath = "/api/v1/hardware/telemetry";

    public static WebApplication MapHardwareTelemetryEndpoints(this WebApplication app)
    {
        app.MapGet(BasePath, (IGatewayHardwareTelemetryStore store) =>
        {
            var snapshots = store.GetAllSnapshots();
            return Results.Ok(new
            {
                schemaVersion = "hydronom.gateway_hardware_telemetry_list.v1",
                vehicleCount = snapshots.Count,
                generatedUtc = DateTimeOffset.UtcNow,
                vehicles = snapshots
            });
        });

        app.MapGet($"{BasePath}/{{vehicleId}}", (string vehicleId, IGatewayHardwareTelemetryStore store) =>
        {
            var snap = store.GetVehicleSnapshot(vehicleId);
            return snap is null
                ? Results.NotFound(new { error = "VEHICLE_HARDWARE_TELEMETRY_NOT_FOUND", vehicleId })
                : Results.Ok(snap);
        });

        app.MapPost(BasePath, (
            HttpContext ctx,
            HardwareSensorSuiteSnapshotV1 snapshot,
            IGatewayHardwareTelemetryStore store,
            IOptionsMonitor<GatewayAuthOptions> authOpts) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.HasAtLeastRole(ctx.User, GatewayOperatorRole.Operator))
            {
                return Results.Json(new { error = "OPERATOR_AUTH_REQUIRED_FOR_HARDWARE_INGEST" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (!store.TryUpdate(snapshot, out var error))
                return Results.BadRequest(new { error = error ?? "INVALID_HARDWARE_TELEMETRY_CONTRACT" });

            return Results.Ok(new { accepted = true, vehicleId = snapshot.VehicleId, sensorCount = snapshot.Sensors.Count, linkCount = snapshot.CommunicationLinks?.Count ?? 0 });
        });

        return app;
    }
}

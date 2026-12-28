using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Hydronom.Studio.Client.Editors;

public enum MissionWaypointKind
{
    GlobalGnssWaypoint = 0,
    LocalRelativeWaypoint = 1,
    DepthHold = 2,
    LoiterStationKeep = 3
}

public sealed record ScenarioWaypointDraft(
    string WaypointId,
    MissionWaypointKind Kind,
    double X,
    double Y,
    double Z,
    double AcceptanceRadiusM = 1.5);

public sealed record ScenarioObstacleDraft(
    string ObstacleId,
    double X,
    double Y,
    double RadiusM);

public sealed record ScenarioMissionDraft(
    string ScenarioId,
    string Name,
    string AutonomyAlgorithmProfile,
    double GeofenceRadiusM,
    IReadOnlyList<ScenarioWaypointDraft> Waypoints,
    IReadOnlyList<ScenarioObstacleDraft> Obstacles);

public sealed record VehicleMissionCapabilitiesSummary(
    string ProfileId,
    bool HasGlobalPositionSensor,
    bool HasDepthSensor,
    bool HasVerticalAuthority,
    bool HasWindSailOnly);

public sealed record MissionCompilationDiagnostic(
    string StepId,
    string ProfileFieldPath,
    string Reason);

public sealed record CompiledMissionPreview(
    bool IsValid,
    string ScenarioId,
    string ProfileId,
    int StepCount,
    double TotalPlannedDistanceM,
    bool EmitsLiveCommand,
    IReadOnlyList<MissionCompilationDiagnostic> Diagnostics,
    string CanonicalSummaryDigestSha256);

/// <summary>
/// Scenario, mission route, and preview-only task graph compiler shared identically between
/// Hydronom Studio UI and headless CLI tools (HYD-F08-04 / HYD-U03).
/// </summary>
public static class MissionScenarioPreviewCompiler
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string SerializeDraft(ScenarioMissionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return JsonSerializer.Serialize(draft, JsonOptions);
    }

    public static ScenarioMissionDraft DeserializeDraft(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Scenario JSON is empty.");
        return JsonSerializer.Deserialize<ScenarioMissionDraft>(json, JsonOptions)
            ?? throw new InvalidDataException("Scenario JSON deserialized to null.");
    }

    /// <summary>
    /// Compiles a drawn scenario route into a preview summary checked against vehicle capabilities.
    /// Strictly preview-only (<c>EmitsLiveCommand == false</c>); rejects global GNSS targets when the
    /// vehicle profile lacks global positioning (e.g., submerged UUV without GNSS/USBL).
    /// </summary>
    public static CompiledMissionPreview CompilePreview(
        ScenarioMissionDraft draft,
        VehicleMissionCapabilitiesSummary vehicleCapabilities)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(vehicleCapabilities);

        var diagnostics = new List<MissionCompilationDiagnostic>();

        if (string.IsNullOrWhiteSpace(draft.ScenarioId))
        {
            diagnostics.Add(new MissionCompilationDiagnostic("scenario", "scenario.id", "ScenarioId is required."));
        }

        if (draft.Waypoints.Count == 0)
        {
            diagnostics.Add(new MissionCompilationDiagnostic("route", "scenario.waypoints", "At least one waypoint is required."));
        }

        double totalDist = 0.0;
        for (int i = 0; i < draft.Waypoints.Count; i++)
        {
            var wp = draft.Waypoints[i];
            if (!double.IsFinite(wp.X) || !double.IsFinite(wp.Y) || !double.IsFinite(wp.Z))
            {
                diagnostics.Add(new MissionCompilationDiagnostic(wp.WaypointId, "scenario.waypoints.position", "Waypoint contains non-finite coordinates."));
                continue;
            }

            if (Math.Sqrt(wp.X * wp.X + wp.Y * wp.Y) > draft.GeofenceRadiusM)
            {
                diagnostics.Add(new MissionCompilationDiagnostic(wp.WaypointId, "scenario.geofenceRadiusM",
                    $"Waypoint '{wp.WaypointId}' lies outside geofence radius {draft.GeofenceRadiusM:F1} m."));
            }

            if (wp.Kind == MissionWaypointKind.GlobalGnssWaypoint && !vehicleCapabilities.HasGlobalPositionSensor)
            {
                diagnostics.Add(new MissionCompilationDiagnostic(
                    wp.WaypointId,
                    "sensors.sensors[kind=Gps]",
                    $"Profile '{vehicleCapabilities.ProfileId}' lacks global positioning sensor; global waypoint '{wp.WaypointId}' is rejected."));
            }

            if ((wp.Kind == MissionWaypointKind.DepthHold || Math.Abs(wp.Z) > 0.25) &&
                (!vehicleCapabilities.HasDepthSensor || !vehicleCapabilities.HasVerticalAuthority))
            {
                diagnostics.Add(new MissionCompilationDiagnostic(
                    wp.WaypointId,
                    "actuation.hasVerticalAuthority|sensors.hasDepthSensor",
                    $"Profile '{vehicleCapabilities.ProfileId}' lacks depth/vertical authority for 3D/depth step '{wp.WaypointId}'."));
            }

            if (i > 0)
            {
                var prev = draft.Waypoints[i - 1];
                double dx = wp.X - prev.X;
                double dy = wp.Y - prev.Y;
                double dz = wp.Z - prev.Z;
                totalDist += Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
        }

        var sb = new StringBuilder();
        sb.AppendFormat(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}|{4:F3}|",
            draft.ScenarioId, vehicleCapabilities.ProfileId, draft.AutonomyAlgorithmProfile, draft.Waypoints.Count, totalDist);
        foreach (var wp in draft.Waypoints)
        {
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0}:{1}:{2:F3},{3:F3},{4:F3};", wp.WaypointId, (int)wp.Kind, wp.X, wp.Y, wp.Z);
        }

        foreach (var d in diagnostics)
        {
            sb.AppendFormat(CultureInfo.InvariantCulture, "ERR:{0}:{1};", d.StepId, d.ProfileFieldPath);
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
        return new CompiledMissionPreview(
            IsValid: diagnostics.Count == 0,
            ScenarioId: draft.ScenarioId,
            ProfileId: vehicleCapabilities.ProfileId,
            StepCount: draft.Waypoints.Count,
            TotalPlannedDistanceM: totalDist,
            EmitsLiveCommand: false,
            Diagnostics: diagnostics,
            CanonicalSummaryDigestSha256: digest);
    }
}

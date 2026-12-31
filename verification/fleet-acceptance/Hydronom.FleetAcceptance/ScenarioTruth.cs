using System.Text.Json;

namespace Hydronom.FleetAcceptance;

public sealed record SiteTruth(string Id, string Zone, double X, double Y, string ObjectKind, double SurfaceSignature, string? AppearsWith);

public sealed record VehicleTruthSpec(string Id, string Name, string ProfileId, double X, double Y, double Z);

public sealed record AcceptanceRules(double MatchRadiusM, double MaxLocalizationErrorM, double MinCorrectShare, int MaxMissed, int MinThreeVehicleObjectives, double MinSeconds, double MaxSeconds);

/// <summary>Scenario truth loaded independently of FleetSim's evaluator types.</summary>
public sealed class ScenarioTruth
{
    public required string Id { get; init; }
    public required double MaxSeconds { get; init; }
    public required SiteTruth[] Sites { get; init; }
    public required VehicleTruthSpec[] Vehicles { get; init; }
    public required AcceptanceRules Rules { get; init; }
    public required Dictionary<string, (double X, double Y, string Kind, double RadiusM, double? MaxSpeedMps)> FinalStates { get; init; }

    public static ScenarioTruth Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var r = doc.RootElement;
        var sites = r.GetProperty("Sites").EnumerateArray().Select(s => new SiteTruth(
            s.GetProperty("Id").GetString()!,
            s.GetProperty("Zone").GetString()!,
            s.GetProperty("X").GetDouble(),
            s.GetProperty("Y").GetDouble(),
            s.GetProperty("ObjectKind").GetString()!,
            s.GetProperty("SurfaceSignature").GetDouble(),
            s.TryGetProperty("AppearsWith", out var aw) && aw.ValueKind == JsonValueKind.String ? aw.GetString() : null)).ToArray();
        var vehicles = r.GetProperty("Vehicles").EnumerateArray().Select(v => new VehicleTruthSpec(
            v.GetProperty("Id").GetString()!,
            v.GetProperty("Name").GetString()!,
            v.GetProperty("ProfileId").GetString()!,
            v.GetProperty("X").GetDouble(),
            v.GetProperty("Y").GetDouble(),
            v.GetProperty("Z").GetDouble())).ToArray();
        var acc = r.GetProperty("Acceptance");
        var finals = new Dictionary<string, (double, double, string, double, double?)>(StringComparer.Ordinal);
        foreach (var f in acc.GetProperty("FinalStates").EnumerateArray())
        {
            var a = f.GetProperty("Arrival");
            finals[f.GetProperty("VehicleId").GetString()!] = (
                f.GetProperty("X").GetDouble(),
                f.GetProperty("Y").GetDouble(),
                a.GetProperty("Kind").GetString()!,
                a.GetProperty("RadiusM").GetDouble(),
                a.TryGetProperty("MaxSpeedMps", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetDouble() : null);
        }
        return new ScenarioTruth
        {
            Id = r.GetProperty("Id").GetString()!,
            MaxSeconds = r.GetProperty("MaxSeconds").GetDouble(),
            Sites = sites,
            Vehicles = vehicles,
            Rules = new AcceptanceRules(
                acc.GetProperty("MatchRadiusM").GetDouble(),
                acc.GetProperty("MaxLocalizationErrorM").GetDouble(),
                acc.GetProperty("MinCorrectShare").GetDouble(),
                acc.GetProperty("MaxMissed").GetInt32(),
                acc.GetProperty("MinThreeVehicleObjectives").GetInt32(),
                acc.GetProperty("MinSeconds").GetDouble(),
                r.GetProperty("MaxSeconds").GetDouble()),
            FinalStates = finals
        };
    }

    public static string ExpectedStatus(SiteTruth site) =>
        site.SurfaceSignature < 0 ? "FalsePositive" : site.ObjectKind == "none" ? "NothingBelow" : "Inspected";
}

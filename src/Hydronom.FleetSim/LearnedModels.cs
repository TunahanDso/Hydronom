using System.Globalization;
using System.Text.Json;

namespace Hydronom.FleetSim;

/// <summary>Turns the learning record of an earlier run into the settings of the next one. A model that failed its test on unseen data is left out.</summary>
internal static class LearnedModels
{
    public static void AddTo(Dictionary<string, Dictionary<string, string>> settings, string folder)
    {
        var files = Directory.GetFiles(folder, "learning-*.json");
        if (files.Length == 0) throw new FileNotFoundException($"No learning record in {folder}");
        foreach (string file in files)
        {
            var r = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
            string id = r.GetProperty("VehicleId").GetString()!;
            if (!r.GetProperty("Accepted").GetBoolean()) continue;
            var m = r.GetProperty("Model");
            if (!settings.TryGetValue(id, out var s)) settings[id] = s = [];
            const string key = "ActiveDigitalTwin:LearnedModel:";
            (s[key + "Enabled"], s[key + "VehicleId"], s[key + "ProfileId"], s[key + "LearningArm"], s[key + "ModelVersion"]) =
                ("true", id, r.GetProperty("ProfileId").GetString()!, "Learned", "learned:" + r.GetProperty("RunId").GetString());
            void Put(string name, JsonElement v) { if (v.ValueKind == JsonValueKind.Number) s[key + name] = v.GetDouble().ToString("R", CultureInfo.InvariantCulture); }
            Put("MassKg", m.GetProperty("MassKg"));
            foreach (string part in new[] { "Inertia", "LinearDrag", "QuadraticDrag", "AngularLinearDrag", "AngularQuadraticDrag" })
                foreach (string axis in new[] { "X", "Y", "Z" }) Put(part + axis, m.GetProperty(part).GetProperty(axis));
        }
    }
}

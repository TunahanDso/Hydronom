using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Discovery;

public sealed class RecordedHydroLinkFixture
{
    public string Schema { get; set; } = "hydrolink-capability-wire-v2";
    public List<string> PagesBase64 { get; set; } = new();
}

public static class RecordedDescriptionLoader
{
    public static string DefaultFixturePath()
    {
        string output = Path.Combine(AppContext.BaseDirectory, "Fixtures", "recorded-hydrolink-pages.json");
        if (File.Exists(output))
            return output;
        return Path.Combine("src", "Hydronom.Discovery", "Fixtures", "recorded-hydrolink-pages.json");
    }

    public static IReadOnlyList<byte[]> LoadHydroLinkPages(string path)
    {
        var fixture = JsonSerializer.Deserialize<RecordedHydroLinkFixture>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidOperationException("RECORDED_FIXTURE_EMPTY");

        var pages = new List<byte[]>();
        foreach (var b64 in fixture.PagesBase64)
        {
            var bytes = Convert.FromBase64String(b64);
            if (!HydroLinkCapabilityPageV2.TryDecode(bytes, out _))
                continue;
            pages.Add(bytes);
        }
        return pages;
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>What the pages of a rescue read out of a record, and the words that they say it with.</summary>
public sealed class RescuePagesTests
{
    private static readonly FleetSceneV1 Scene = new("operation_confluence_storm", "Test", "r", 9, 60, 120, 100, -110, -110, 110, 3, 3, new float[9], [], [], [], [],
        [new("cf-demirag", "Demirağ", "air", "p", 0.6, []), new("cf-mavera", "Mavera", "surface", "q", 2.3, []), new("cf-arazi", "Arazi", "ground", "g", 0.6, [])], new(0, 0, 0), new(0, 0, 0), new(0, 0, 0), new(0, 0, 0), "Disabled", "Fixed", "0123456789")
    { Basin = new(9, "storm", 9, 6, 1, [0], [], [], [new("cinar-adasi", "Çınar Adası", 0, 0)], [], "Energy") };

    private static Localizer In(string language) { var text = new Localizer(); text.Use(language); return text; }

    [Theory]
    [InlineData("ChargeBegin on cf-mavera: 0.01 m off the middle, 0.71 m to the edge, -0.01 m/s down, 0.02 m/s sideways, deck 1.1°", "Demirağ, Mavera güvertesinde şarja başladı")]
    [InlineData("ChargeEnd on cf-mavera: 0.37 m off the middle, 0.42 m to the edge, 0.01 m/s down, 0.01 m/s sideways, deck 1.0°, 124.1 Wh over all, the boat gives no more", "Demirağ güvertede şarjı bitirdi, toplam 124.1 Wh")]
    [InlineData("Contact on cf-mavera: 0.02 m off the middle, 0.71 m to the edge, 0.30 m/s down, 0.02 m/s sideways, deck 1.1°", "Demirağ güverteye değdi, ortadan 0.02 m")]
    public void What_happens_on_the_deck_is_said_in_words(string said, string expected) =>
        Assert.Equal(expected, ReliefText.Event(new(1, "world", "deck", "cf-demirag", said), Scene, In("tr")));

    [Theory]
    [InlineData("cf-mavera:BUSY cf-arazi:NO_WAY", "Mavera: başka işim var · Arazi: ")]
    [InlineData("HAS_38_NEEDS_126", "enerjim 38 Wh, gereken 126 Wh")]
    [InlineData("by cf-mavera", "Mavera")]
    public void A_reason_names_the_vehicle_and_the_figures(string code, string expected) => Assert.StartsWith(expected, ReliefText.Reason(code, Scene, In("tr")));

    [Fact]
    public void Ids_of_the_record_get_the_names_of_the_scene()
    {
        Assert.Equal("Çınar Adası", ReliefText.Place("cinar-adasi", Scene, In("tr")));
        Assert.Equal("Kayıt 14", ReliefText.Place("cf-arazi-14", Scene, In("tr")));
        Assert.Equal("Landing to charge", FleetViewModel.TaskName("local:charge", In("en"), Scene));
    }

    [Fact]
    public void The_energy_account_leaves_nothing_unexplained_and_says_so_when_something_is_missing()
    {
        FleetVehicleFrameV1 With(FleetEnergyV1 e) => new("cf-demirag", new(0, 0, 0), new(0, 0, 0), 0, 0, 0, true, null, null, null, 0, 0)
        { Detail = new(1, "", "", null, 0, 0, "", null, null, 0, "", 0, null, e, [], [], 0, new("Disabled", null, 0, null, 0, 0, 0, 0, null, 0, false), 0) };
        // 266 and 60 from the charger, less 150 + 12 + 4 + 0.5 + 3 of the servos.
        var whole = new FleetEnergyV1(266, 156.5, 150, 12, 4, 0.5, 0, 0, 0, 10, 58.5, 900) { ChargedWh = 60, ServoWh = 3 };
        Assert.Equal(0, FleetInsight.Account(With(whole))!.UnexplainedWh, 6);
        Assert.Equal(3, FleetInsight.Account(With(whole with { ServoWh = null }))!.UnexplainedWh, 6);
    }

    [Fact]
    public void Groups_are_compared_only_over_seeds_that_all_of_them_flew()
    {
        ExperimentRow Row(string group, int seed, int served) => JsonSerializer.Deserialize<ExperimentRow>("{}")! with { Group = group, Seed = seed, Variant = "storm", Served = served, People = 6 };
        var groups = FleetInsight.Groups([Row("A", 1, 1), Row("A", 2, 3), Row("D", 1, 4), Row("D", 2, 2), Row("D", 3, 6)]);
        Assert.All(groups, g => Assert.Equal(2, g.Runs));
        Assert.Equal(2, groups.Single(g => g.Group == "A").Served, 6);
        Assert.Equal(3, groups.Single(g => g.Group == "D").Served, 6); // The six of seed 3 have no counterpart.
    }

    [Fact]
    public void Every_text_that_the_pages_ask_for_by_its_whole_name_exists()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Hydronom.sln"))) root = Path.GetDirectoryName(root)!;
        string[] files = [.. Directory.EnumerateFiles(Path.Combine(root, "src", "Hydronom.Studio", "Views", "Pages"), "*.cs"), Path.Combine(root, "src", "Hydronom.Studio", "Controls", "BasinMap.cs"), Path.Combine(root, "src", "Hydronom.Studio.Client", "Fleet", "FleetInsight.cs")];
        string[] keys = [.. files.SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(fleet\\.[A-Za-z0-9_.-]*[A-Za-z0-9])\"").Select(m => m.Groups[1].Value)).Distinct()];
        var known = Localizer.ReadResource("tr").Keys.ToHashSet();
        Assert.True(keys.Length > 100);
        Assert.Equal([], keys.Where(k => !known.Contains(k)));
    }
}

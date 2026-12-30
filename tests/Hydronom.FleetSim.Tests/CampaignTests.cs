using System.Text.Json;
using Hydronom.FleetSim.Evaluation;
using Xunit;

namespace Hydronom.FleetSim.Tests;

public sealed class CampaignTests
{
    [Fact]
    public void Campaign_covers_each_group_seed_and_mode_once()
    {
        var runs = Campaign.Missions(Path.Combine(AppContext.BaseDirectory, "Scenarios"), Enumerable.Range(1, 10));
        Assert.Equal(150, runs.Length);
        Assert.Equal(150, runs.Select(r => r.Id).Distinct().Count());
        Assert.All(runs, r => Assert.Null(r.Until)); // Whole missions only.
        Assert.Equal("nominal-s1-off", runs[0].Id); // The same names as in the campaigns of P08.
    }

    [Fact]
    public void Each_trouble_has_a_strength_that_does_something()
    {
        // A radio outage of strength 0 loses no message, so a case would look passed without having been flown.
        var events = Campaign.Landings([1]).Concat(Campaign.Energy([1])).Concat(Campaign.Sensors([1])).SelectMany(r => r.Events).ToArray();
        Assert.All(events.Where(e => e.Kind is "RfOutage" or "EnergyDrop" or "GnssDegraded" or "DelayedSensor"), e => Assert.True(e.A > 0, e.Kind));
        Assert.All(events.Where(e => e.Kind == "Wind"), e => Assert.True(e.A + e.B > 0));
        Assert.All(events, e => Assert.True(e.DurationS > 0));
        Assert.All(events.Where(e => e.Kind == "SensorLost"), e => Assert.Contains('/', e.Target!));
    }

    [Fact]
    public void Drive_faults_hit_both_sides_in_the_same_way()
    {
        var runs = Campaign.DriveFaults([3, 5]);
        Assert.Equal(48, runs.Length);
        foreach (var same in runs.GroupBy(r => (r.Drive!.Kind, r.Drive.Value, r.Drive.ForS, r.Seed))) Assert.Equal([0, 1], same.Select(r => r.Drive!.Channel).Order());
        Assert.All(runs, r => Assert.All(r.Events, e => Assert.Equal("bh-mavera", e.Target)));
    }

    [Fact]
    public void Table_tells_when_the_fault_was_noticed_and_who_was_blamed()
    {
        string folder = Directory.CreateTempSubdirectory("hydronom-drives-").FullName;
        try
        {
            var run = Campaign.DriveFaults([3]).First(r => r.Id == "loss50-port-minute-s3");
            string record = Directory.CreateDirectory(Path.Combine(folder, run.Id)).FullName;
            File.WriteAllText(Path.Combine(record, "scene.json"), """{"Boats":[{"Id":"trawler","LengthM":12}]}""");
            File.WriteAllText(Path.Combine(record, "summary.json"), """{"Contacts":[{"VehicleId":"bh-mavera","Kind":"NearMiss"}]}""");
            static string Frame(double t, double x, double share) => JsonSerializer.Serialize(new
            {
                T = t, Boats = new[] { new { Id = "trawler", X = 20.0, Y = 0.0 } },
                Vehicles = new[] { new { Id = "bh-mavera", Position = new { X = x, Y = 0.0 }, Velocity = new { X = 1.0, Y = 0.0 }, Detail = new { Drives = new { Shares = new[] { share, 1.0 }, StuckN = new[] { 0.0, 0.0 }, CanSteer = true } } } }
            });
            File.WriteAllLines(Path.Combine(record, "frames.jsonl"), [Frame(430, 0, 1), Frame(441, 1, 1), Frame(446, 6, 0.5), Frame(490, 8, 0.5), Frame(512, 0, 1)]);
            string row = Campaign.DriveTable([run], folder).Split('\n')[1];
            Assert.Equal("loss50-port-minute-s3,0,ActuatorWeak,0.5,60,3,0,1,6,490,6,False,0.5,12,0,1,1", row);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Landing_is_judged_by_the_state_just_before_the_ground()
    {
        string folder = Directory.CreateTempSubdirectory("hydronom-landings-").FullName;
        try
        {
            var run = Campaign.Landings([1])[0];
            string record = Directory.CreateDirectory(Path.Combine(folder, run.Id)).FullName;
            File.WriteAllText(Path.Combine(record, "scene.json"), """{"Pad":{"X":25,"Y":-468,"Z":0}}""");
            File.WriteAllText(Path.Combine(record, "summary.json"), """{"Contacts":[]}""");
            File.WriteAllText(Path.Combine(record, "events.jsonl"), """{"Text":"goes around: too far from the pad"}""");
            static string Frame(double t, double z, double vx, double vz) => JsonSerializer.Serialize(new { T = t, Vehicles = new[] { new { Id = "bh-demirag", Position = new { X = 28.0, Y = -464.0, Z = z }, Velocity = new { X = vx, Y = 0.0, Z = vz } } } });
            // On the ground before the start, in the air, just above the pad, down.
            File.WriteAllLines(Path.Combine(record, "frames.jsonl"), [Frame(0, 0, 0, 0), Frame(100, 40, 6, 0), Frame(600, 0.4, 0.3, -0.8), Frame(601, 0, 0, 0)]);
            Assert.Equal("as-planned-s1,1,601,5,0.3,0.8,1,0,0,0", Campaign.LandingTable([run], folder).Split('\n')[1]);
        }
        finally { Directory.Delete(folder, true); }
    }
}

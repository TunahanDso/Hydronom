using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.GroundStation.Operations;
using Hydronom.Runtime.Fleet;
using Hydronom.Simulation.Fleet;
using Xunit;

namespace Hydronom.FleetSim.Tests;

/// <summary>An aircraft that comes home. The hull of the test flies where it is told, with the errors that a test gives it.</summary>
public partial class CooperationTests
{
    private sealed class Bird
    {
        public readonly Hull Hull = new() { Position = new(30, 0, 30) };
        public readonly FleetVehicleAgent Agent;
        public readonly List<FleetTaskReport> Ended = [];
        public readonly List<string> Log = [];
        /// <summary>Moves the hull away from its order by this much, m/s.</summary>
        public Vec3 Gust;
        private int _n;

        public Bird() => Agent = new(Hull, new("air", "Bird", "p", "Vtol", ["air"], ["aerial-survey"], 1.3, 0.25, 6, 1.5, 0, 4000, 0.2, true, true, ["rf"]),
            new("air", "Bird", "", "p", "run", "s", 1, new(0, 0, 0), 0, 100, 6, 0.5, 0.25, ["rf"], new(0, 0, 0), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));

        public double Height => Hull.Position.Z;

        public void Fly(double seconds, Action? each = null)
        {
            for (int k = 0; k < seconds * 20; k++)
            {
                Hull.NowS += 0.05;
                _n++;
                each?.Invoke();
                if (Hull.Goals.Count > 0 && !(Hull.Cleared && Height <= 0))
                {
                    var to = Hull.Goals[^1].To;
                    var d = to - Hull.Position;
                    double flat = Math.Sqrt(d.X * d.X + d.Y * d.Y), level = Math.Min(flat, 4) / 1.5;
                    var v = new Vec3(flat < 0.01 ? 0 : d.X / flat * level, flat < 0.01 ? 0 : d.Y / flat * level, Math.Clamp(d.Z, -1.5, 1.5)) + (Height > 0 ? Gust : Vec3.Zero);
                    if (Height <= 0 && v.Z < 0) v = Vec3.Zero;
                    var p = Hull.Position + v * 0.05;
                    (Hull.Velocity, Hull.Position) = (v, p with { Z = Math.Max(0, p.Z) });
                    if (Math.Abs(d.Z) < 0.4 && flat < 1) Hull.Legs++;
                }
                else Hull.Velocity = Vec3.Zero;
                Agent.Update(new(_n, 0, 0, new(0, 0, 0), 0) { Inbox = _n == 30 ? [new("rf", FleetWire.Encode(FleetWire.Envelope("GROUND", "air", Home(), Hull.NowUtc)), false)] : null });
                var (outbox, log) = Agent.Drain();
                Log.AddRange(log);
                Ended.AddRange(outbox.Select(o => FleetWire.Decode(o.Text)?.Payload).OfType<FleetTaskReport>().Where(r => r.State == "Ended"));
            }
        }

        private FleetCommand Home() => new()
        {
            CommandId = "home", SourceNodeId = "GROUND", TargetNodeId = "air", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(Hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
            Args = new Dictionary<string, string> { ["missionId"] = "return:air", ["missionType"] = "return", ["targetX"] = "0", ["targetY"] = "0", ["meta.domain"] = "air", ["meta.needs"] = "", ["meta.revision"] = "1" }
        };
    }

    [Fact]
    public void Aircraft_goes_down_over_its_pad_and_not_over_the_place_where_the_descent_began()
    {
        var b = new Bird();
        b.Fly(150);
        Assert.Equal(("Completed", "LANDED"), (b.Ended[0].Outcome, b.Ended[0].Reason));
        Assert.All(b.Hull.Goals.Where(g => g.Name is "FleetLand" or "FleetLandApproach"), g => Assert.Equal((0, 0), (g.To.X, g.To.Y)));
        Assert.Equal(0, b.Agent.GoArounds);
    }

    [Fact]
    public void A_gust_on_the_last_metres_sends_it_up_again_and_the_next_attempt_lands()
    {
        var b = new Bird();
        bool blown = false;
        b.Fly(220, () =>
        {
            bool low = b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLand" && b.Height < 2.5;
            b.Gust = low && !blown ? new(2.2, 0, 0) : Vec3.Zero;
            if (b.Agent.GoArounds > 0) blown = true;
        });
        Assert.Contains(b.Log, l => l.StartsWith("goes around", StringComparison.Ordinal));
        Assert.Equal(("Completed", "LANDED"), (b.Ended[0].Outcome, b.Ended[0].Reason));
        Assert.True(Math.Abs(b.Hull.Position.X) < 1);
    }

    [Fact]
    public void Without_energy_for_another_attempt_it_lands_rather_than_climbs_into_its_reserve()
    {
        var b = new Bird();
        b.Hull.RemainingWh = 22; // Reserve 20 Wh, another attempt takes about 6.
        b.Fly(200, () => b.Gust = b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLand" && b.Height < 2.5 ? new(1.2, 0, 0) : Vec3.Zero);
        Assert.Equal(0, b.Agent.GoArounds);
        Assert.Equal(0, b.Height);
    }

    /// <summary>
    /// The satellites are disturbed: the position that the vehicle believes in wanders about 1.5 m around the place. Waiting for one metre took 40 s in the air, and at the
    /// end the reserve was touched. It comes down within half a minute, and at once when it has energy for nothing else.
    /// </summary>
    [Theory]
    [InlineData(60, 32)]
    [InlineData(20.8, 20)]
    public void A_position_that_wanders_does_not_keep_it_in_the_air(double leftWh, double mostS)
    {
        var b = new Bird();
        double over = double.NaN, down = double.NaN;
        b.Fly(200, () =>
        {
            double t = b.Hull.NowS;
            bool gate = b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLandApproach" && b.Height < 5;
            if (gate) b.Hull.RemainingWh = Math.Min(b.Hull.RemainingWh, leftWh);
            if (gate && double.IsNaN(over)) over = t;
            // Held at 1.5 m from the place, on a circle.
            if (gate || b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLand") b.Gust = new Vec3(1.5 * Math.Cos(0.25 * t), 1.5 * Math.Sin(0.25 * t), 0) * (1 / 1.5) + new Vec3(-0.375 * Math.Sin(0.25 * t), 0.375 * Math.Cos(0.25 * t), 0); else b.Gust = Vec3.Zero;
            if (!double.IsNaN(over) && double.IsNaN(down) && b.Height <= 0) down = t;
        });
        Assert.InRange(down - over, 5, mostS);
        Assert.Equal(("Completed", "LANDED"), (b.Ended[0].Outcome, b.Ended[0].Reason));
        Assert.True(Math.Sqrt(Math.Pow(b.Hull.Position.X, 2) + Math.Pow(b.Hull.Position.Y, 2)) < 2);
    }

    [Fact]
    public void Without_a_position_it_waits_at_its_height_and_goes_down_when_the_position_is_back()
    {
        var b = new Bird();
        bool lost = false;
        b.Fly(60, () => { if (b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLandApproach" && b.Height < 15) lost = true; b.Hull.KnowsPlace = !lost; });
        Assert.True(lost && b.Height > 5, $"{lost} {b.Height}");
        Assert.DoesNotContain(b.Ended, r => r.Outcome == "Completed");
        b.Hull.KnowsPlace = true;
        b.Fly(100);
        Assert.Equal(("Completed", "LANDED"), (b.Ended[0].Outcome, b.Ended[0].Reason));
    }

    [Fact]
    public void Standing_beside_the_pad_is_not_landed_and_it_tries_again()
    {
        var b = new Bird();
        bool pushed = false;
        b.Fly(260, () =>
        {
            b.Gust = !pushed && b.Hull.Goals.Count > 0 && b.Hull.Goals[^1].Name == "FleetLand" && b.Height is > 0 and < 0.85 ? new(12, 0, 0) : Vec3.Zero;
            if (b.Agent.GoArounds > 0) pushed = true;
        });
        Assert.Contains(b.Log, l => l.Contains("beside the place", StringComparison.Ordinal));
        Assert.Equal(("Completed", "LANDED"), (b.Ended[0].Outcome, b.Ended[0].Reason));
        Assert.True(Math.Abs(b.Hull.Position.X) < 1);
    }
}

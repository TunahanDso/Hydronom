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

public sealed partial class CooperationTests
{
    /// <summary>A boat with radio and sound that has heard a diver under water.</summary>
    private sealed class RelayBoat
    {
        private readonly Hull _hull = new();
        private readonly FleetVehicleAgent _agent;
        private int _n;

        public RelayBoat()
        {
            _agent = new(_hull, new Boat().Agent.Ability with { Links = ["rf", "acoustic"] },
                new("usv", "Boat", "", "p", "run", "s", 1, new(0, 0, 0), 0, 100, 1.5, 0.5, 0.3, ["rf", "acoustic"], new(0, 0, 0), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));
            Hear("acoustic", "sub", Track("sub", new(30, 0, -8), Vec3.Zero, 1, 1), "BROADCAST");
        }

        public FleetOutboxV1[] Hear(string link, string from, object payload, string to)
        {
            _hull.NowS += 0.05;
            _agent.Update(new(1, 0, 0, new(0, 0, 0), -20) { Inbox = [new(link, FleetWire.Encode(FleetWire.Envelope(from, to, payload, _hull.NowUtc, id: $"m{++_n}")), false)] });
            return _agent.Drain().Outbox;
        }

        /// <summary>What it sends in the next seconds about orders.</summary>
        public List<(double At, string Link, string Id, object Payload)> Wait(double seconds)
        {
            var sent = new List<(double, string, string, object)>();
            for (double end = _hull.NowS + seconds; _hull.NowS < end;)
            {
                _hull.NowS += 0.05;
                _agent.Update(new(1, 0, 0, new(0, 0, 0), -20));
                foreach (var o in _agent.Drain().Outbox)
                    if (FleetWire.Decode(o.Text)?.Payload is { } p and (FleetCommand or FleetCommandResult)) sent.Add((_hull.NowS, o.Link, o.Id, p));
            }
            return sent;
        }

        public FleetCommand Order(string id, string type = "AssignMission", double liveS = 300) => new()
        {
            CommandId = id, SourceNodeId = "GROUND", TargetNodeId = "sub", CommandType = type, TimestampUtc = new DateTimeOffset(_hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(liveS),
            Args = new Dictionary<string, string> { ["missionId"] = "inspect:M9", ["missionType"] = "inspect" }
        };
    }

    [Fact]
    public void Relay_repeats_an_order_into_the_water_until_it_hears_the_answer()
    {
        var boat = new RelayBoat();
        Assert.Single(boat.Hear("rf", "GROUND", boat.Order("c1"), "sub"), o => o.Link == "acoustic" && o.To == "sub");
        var again = Assert.Single(boat.Wait(10));
        Assert.Equal(("acoustic", "c1"), (again.Link, ((FleetCommand)again.Payload).CommandId));
        // The answer goes up to the station, and the order is not said again.
        var up = boat.Hear("acoustic", "sub", new FleetCommandResult { CommandId = "c1", SourceNodeId = "sub", TargetNodeId = "GROUND", Success = true }, "GROUND");
        Assert.Single(up, o => o.Link == "rf" && FleetWire.Decode(o.Text)?.Payload is FleetCommandResult);
        Assert.Empty(boat.Wait(40));
        // The station asks again because the answer was lost on the radio: it gets the answer from here, and the water stays quiet.
        var reply = Assert.Single(boat.Hear("rf", "GROUND", boat.Order("c1"), "sub"), o => FleetWire.Decode(o.Text)?.Payload is FleetCommand or FleetCommandResult);
        Assert.Equal("rf", reply.Link);
        Assert.IsType<FleetCommandResult>(FleetWire.Decode(reply.Text)!.Payload);
    }

    [Fact]
    public void Relay_gives_up_and_never_repeats_what_is_void()
    {
        var boat = new RelayBoat();
        boat.Hear("rf", "GROUND", boat.Order("c1"), "sub");
        var sent = boat.Wait(60);
        Assert.Equal(3, sent.Count);
        Assert.Equal(3, sent.Select(s => s.Id).Distinct().Count()); // Otherwise the diver would take them for doubles of one that it never got.
        // A cancelled order must not come after its cancellation.
        boat.Hear("rf", "GROUND", boat.Order("c2"), "sub");
        boat.Hear("rf", "GROUND", boat.Order("c3", "CancelMission"), "sub");
        Assert.All(boat.Wait(60), s => Assert.Equal("c3", ((FleetCommand)s.Payload).CommandId));
        // An order that has run out is not repeated.
        boat.Hear("rf", "GROUND", boat.Order("c4", liveS: 5), "sub");
        Assert.Empty(boat.Wait(30));
    }
}

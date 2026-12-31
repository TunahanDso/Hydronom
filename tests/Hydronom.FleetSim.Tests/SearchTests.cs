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

/// <summary>What a diver concludes when its place and that of the object are not known exactly.</summary>
public partial class CooperationTests
{
    /// <summary>A diver over flat ground. It moves where it is told in its own estimate; the object lies where the test puts it in that same estimate.</summary>
    private sealed class Searcher
    {
        public readonly Hull Hull = new() { Position = new(20, 0, -5) };
        public readonly FleetVehicleAgent Agent;
        public readonly List<string> Log = [];
        public FleetTaskReport? End;

        public Searcher(double std, Vec3? thing, double targetStd = 0.8, double seconds = 900)
        {
            Hull.Std = std;
            Agent = new(Hull, new("sub", "Sub", "p", "Submarine", ["underwater"], ["underwater-inspection"], 0.3, 0.15, 0.7, 0.2, 40, 9000, 0.2, false, true, ["acoustic"]),
                new("sub", "Sub", "", "p", "run", "s", 1, new(0, 0, -5), 0, 100, 0.8, 0.5, 0.3, ["acoustic"], new(0, 0, -5), [], 500, "Shadow", "Fixed", "", 1, "GROUND"));
            double yaw = 0;
            for (int k = 0; k < seconds * 20 && End is null; k++)
            {
                Hull.NowS += 0.05;
                if (Hull.Goals.Count > 0)
                {
                    int leg = Math.Min(_leg, Math.Max(0, Hull.Route.Count - 1));
                    var to = Hull.Goals[^1].Name.StartsWith("FleetDive", StringComparison.Ordinal) || Hull.Goals[^1].Name.StartsWith("FleetDesc", StringComparison.Ordinal) ? Hull.Position with { Z = Hull.Goals[^1].To.Z } : Hull.Route.Count > 0 ? Hull.Route[leg] : Hull.Goals[^1].To;
                    if (_goals != Hull.Goals.Count) (_goals, _leg) = (Hull.Goals.Count, 0);
                    var d = to - Hull.Position;
                    double length = d.Length;
                    if (length > 0.05)
                    {
                        Hull.Velocity = d * (0.8 / length);
                        Hull.Position += Hull.Velocity * 0.05;
                        if (Math.Abs(d.X) + Math.Abs(d.Y) > 0.5) yaw = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
                    }
                    if (length < 1 && ++_leg >= Math.Max(1, Hull.Route.Count)) { Hull.Legs++; _leg = Math.Max(0, Hull.Route.Count - 1); }
                }
                Hull.Heading = yaw;
                FleetReturnV1[]? seen = null;
                bool looks = k % 5 == 0;
                if (looks && thing is { } o)
                {
                    double dx = o.X - Hull.Position.X, dy = o.Y - Hull.Position.Y, r = Math.Sqrt(dx * dx + dy * dy), b = Math.IEEERemainder(Math.Atan2(dy, dx) * 180 / Math.PI - yaw, 360);
                    if (r < 25 && Math.Abs(b) < 60) seen = [new("sonar", "object", r, b, 0, 1.5, 0.7, r < 8 ? "lost-anchor" : "unclear")];
                }
                Agent.Update(new(k, 0, 0, new(0, 0, 0), -17)
                {
                    Swept = looks ? ["sonar"] : null, Returns = seen, SensedAt = Hull.NowS,
                    Inbox = k == 30 ? [new("acoustic", FleetWire.Encode(FleetWire.Envelope("GROUND", "sub", new FleetCommand
                    {
                        CommandId = "c", SourceNodeId = "GROUND", TargetNodeId = "sub", CommandType = "AssignMission", TimestampUtc = new DateTimeOffset(Hull.NowUtc, TimeSpan.Zero), TimeToLive = TimeSpan.FromSeconds(60),
                        Args = new Dictionary<string, string> { ["missionId"] = "inspect:M9", ["missionType"] = "inspect", ["targetX"] = "0", ["targetY"] = "0", ["meta.z"] = "-14", ["meta.std"] = targetStd.ToString(CultureInfo.InvariantCulture), ["meta.domain"] = "underwater", ["meta.needs"] = "underwater-inspection", ["meta.revision"] = "1" }
                    }, Hull.NowUtc)), false)]
                        : k % 1200 == 600 ? [new("acoustic", FleetWire.Encode(FleetWire.Envelope("GROUND", "sub", new TaskReceipt("none", 1), Hull.NowUtc, id: $"beat{k}")), false)] : null // The station is heard.
                });
                var (outbox, log) = Agent.Drain();
                Log.AddRange(log);
                End ??= outbox.Select(x => FleetWire.Decode(x.Text)?.Payload).OfType<FleetTaskReport>().FirstOrDefault(r => r.State == "Ended");
            }
        }

        private int _leg, _goals;
        public string Verdict => End?.Result?.GetValueOrDefault("verdict") ?? "";
        public double Unseen => double.Parse(End!.Result!["unseen"], CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Object_that_lies_where_the_own_error_puts_it_is_not_reported_as_nothing()
    {
        // The case of seed 5: the diver stood above the anchor, but believed to be 9 m away from it, with a spread of 3 m.
        var s = new Searcher(3, new(-6.5, 6, -16));
        Assert.True(s.Verdict == "confirmed", string.Join('\n', s.Log));
    }

    [Fact]
    public void Nothing_there_is_said_only_after_a_look_at_nearly_all_places_where_it_could_be()
    {
        var well = new Searcher(0.5, null);
        var badly = new Searcher(7, null, seconds: 3000);
        Assert.True(badly.End?.Result is not null, string.Join('\n', badly.Log) + $"{badly.Agent.Activity} {badly.Hull.Position} {badly.Hull.LegName}");
        Assert.Equal("refuted", well.Verdict);
        Assert.InRange(well.Unseen, 0, 0.05);
        Assert.Contains(badly.Log, l => l.StartsWith("looks on around", StringComparison.Ordinal));
        // Whatever it says in the end, it says it by what it has seen.
        Assert.Equal(badly.Unseen < 0.05 ? "refuted" : "inconclusive", badly.Verdict);
    }

    [Fact]
    public void Diver_that_hardly_knows_where_it_is_leaves_the_question_open()
    {
        var s = new Searcher(14, null, 5, 3000);
        Assert.True(s.End is not null, string.Join('\n', s.Log));
        Assert.True(s.Verdict == "inconclusive", string.Join('\n', s.Log));
        Assert.True(s.Unseen > 0.05);
    }
}

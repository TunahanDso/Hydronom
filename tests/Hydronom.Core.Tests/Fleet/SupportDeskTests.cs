using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

/// <summary>One work has one holder, also when messages are lost, late or come from somebody whose time is over.</summary>
public sealed class SupportDeskTests
{
    private const double Answer = 4, Lease = 150, Grace = 6;

    private static SupportCall Call(string id = "ulastir-1", double deadline = 3000) => new(id, 0, "", "deliver", 100, 50, 0, 5, 0.8, 0, deadline);
    private static SupportOffer Offer(SupportCase c, string helper, double arrives = 100, double reserve = 100, double importance = 0, string reason = "") =>
        new(c.Call.CallId, c.Call.Revision, helper, reason, arrives, 40, 20, reserve, importance, 1);
    private static SupportUpdate Update(SupportCase c, string helper, SupportState state, double at, long? revision = null, string reason = "") =>
        new(c.Call.CallId, revision ?? c.Call.Revision, helper, state, at, 0.5, 60, reason);

    private static (SupportDesk Desk, SupportCase Case) Held(string helper = "arazi")
    {
        var desk = new SupportDesk("ground", Answer, Lease);
        var c = desk.Open(0, Call());
        desk.Tick(0);
        desk.Receive(1, Offer(c, helper));
        desk.Tick(Answer);
        desk.Receive(5, new SupportAnswer(c.Call.CallId, c.Call.Revision, helper, true, ""));
        desk.Drain();
        return (desk, c);
    }

    [Fact]
    public void The_whole_life_of_a_request_is_recorded_in_order()
    {
        var (desk, c) = Held();
        desk.Receive(6, Update(c, "arazi", SupportState.EnRoute, 6));
        desk.Receive(80, Update(c, "arazi", SupportState.Assisting, 80));
        desk.Receive(100, Update(c, "arazi", SupportState.Completed, 100, reason: "HANDED_OVER"));
        Assert.Equal([SupportState.Requested, SupportState.Offered, SupportState.Negotiating, SupportState.Accepted, SupportState.EnRoute, SupportState.Assisting, SupportState.Completed], c.Steps.Select(s => s.State));
        Assert.False(c.IsOpen);
        Assert.Contains(desk.Drain(), m => m is { To: "arazi", Message: SupportReceipt });
    }

    [Fact]
    public void The_better_offer_wins_and_a_refusal_is_never_chosen()
    {
        var desk = new SupportDesk("ground", Answer, Lease);
        var c = desk.Open(0, Call());
        desk.Tick(0);
        desk.Receive(1, Offer(c, "far", arrives: 500));
        desk.Receive(1, Offer(c, "refuses", arrives: 1, reason: "ENERGY"));
        desk.Receive(2, Offer(c, "busy", arrives: 90, importance: 0.9));
        desk.Receive(2, Offer(c, "near", arrives: 120));
        desk.Tick(Answer);
        Assert.Equal("near", c.Helper);
        Assert.Single(desk.Drain(), m => m.Message is SupportAward);
    }

    [Fact]
    public void An_award_without_an_answer_blocks_the_work_until_its_lease_is_over()
    {
        // The award may have arrived although the answer did not. Two holders would be worse than a late one.
        var desk = new SupportDesk("ground", Answer, Lease);
        var c = desk.Open(0, Call());
        desk.Tick(0);
        desk.Receive(1, Offer(c, "arazi"));
        desk.Tick(Answer);
        desk.Drain();
        for (double t = Answer; t < Answer + Lease + Grace; t++)
        {
            desk.Tick(t);
            var said = desk.Drain();
            Assert.DoesNotContain(said, m => m.Message is SupportCall);
            // The award itself may be said again, but only the same one: to the same helper, with the same revision and the same end.
            Assert.All(said, m => Assert.True(m is { To: "arazi", Message: SupportAward { Helper: "arazi", Call.Revision: 1 } a } && a.UntilS == Answer + Lease || m.Message is SupportCancel));
        }
        desk.Tick(Answer + Lease + Grace + 1);
        Assert.Contains(desk.Drain(), m => m.Message is SupportCall { Revision: 2 });
    }

    [Fact]
    public void An_award_that_is_lost_once_costs_seconds_and_not_a_lease()
    {
        var desk = new SupportDesk("ground", Answer, Lease);
        var c = desk.Open(0, Call());
        desk.Tick(0);
        desk.Receive(1, Offer(c, "arazi"));
        desk.Tick(Answer);
        desk.Drain(); // Nobody hears this one.
        double heard = double.NaN;
        for (double t = Answer; t < 30 && double.IsNaN(heard); t += 0.5)
        {
            desk.Tick(t);
            if (desk.Drain().Any(m => m.Message is SupportAward)) desk.Receive(heard = t, new SupportAnswer(c.Call.CallId, 1, "arazi", true, ""));
        }
        Assert.InRange(heard, Answer, Answer + 4);
        Assert.Equal((SupportState.Accepted, 1L), (c.State, c.Call.Revision));
        desk.Tick(heard + 5);
        Assert.DoesNotContain(desk.Drain(), m => m.Message is SupportAward);
    }

    [Fact]
    public void After_a_partition_the_work_goes_to_another_and_the_old_authority_is_worth_nothing()
    {
        var (desk, c) = Held();
        double over = c.UntilS + Grace;
        desk.Tick(over - 0.5);
        Assert.Equal("arazi", c.Helper); // Not a moment before the time that it was given.
        desk.Tick(over + 0.5);
        Assert.Null(c.Helper);
        Assert.Equal(2, c.Call.Revision);
        Assert.Equal([SupportState.Expired, SupportState.Reassigned], c.Steps.TakeLast(2).Select(s => s.State));
        desk.Tick(over + 2);
        desk.Receive(over + 3, Offer(c, "mavera"));
        desk.Tick(over + 7);
        desk.Receive(over + 8, new SupportAnswer(c.Call.CallId, 2, "mavera", true, ""));
        desk.Drain();
        // The first one comes back and speaks for the work that it no longer holds.
        desk.Receive(over + 9, Update(c, "arazi", SupportState.EnRoute, over + 9, revision: 1));
        desk.Receive(over + 9, Update(c, "arazi", SupportState.Failed, over + 9, revision: 1));
        desk.Receive(over + 9, new SupportAnswer(c.Call.CallId, 1, "arazi", true, ""));
        Assert.Equal("mavera", c.Helper);
        Assert.Equal(SupportState.Accepted, c.State);
        Assert.Equal(1, desk.Reassignments);
    }

    [Fact]
    public void Work_that_was_done_out_of_earshot_is_done_and_its_new_holder_is_called_off()
    {
        var (desk, c) = Held();
        double over = c.UntilS + Grace + 1;
        desk.Tick(over);
        desk.Tick(over + 2);
        desk.Receive(over + 3, Offer(c, "mavera"));
        desk.Tick(over + 7);
        desk.Receive(over + 8, new SupportAnswer(c.Call.CallId, 2, "mavera", true, ""));
        desk.Drain();
        desk.Receive(over + 20, Update(c, "arazi", SupportState.Completed, over - 30, revision: 1, reason: "HANDED_OVER"));
        Assert.Equal(SupportState.Completed, c.State);
        var said = desk.Drain();
        Assert.Contains(said, m => m is { To: "mavera", Message: SupportCancel { Reason: "DONE_BY_arazi" } });
        Assert.Contains(said, m => m is { To: "arazi", Message: SupportReceipt });
    }

    [Fact]
    public void Each_word_from_the_holder_makes_its_time_longer()
    {
        var (desk, c) = Held();
        for (double t = 10; t < 1000; t += 10) { desk.Receive(t, Update(c, "arazi", SupportState.EnRoute, t)); desk.Tick(t); }
        Assert.Equal("arazi", c.Helper);
        Assert.Equal(1, c.Awards);
        Assert.True(c.UntilS > 1000);
    }

    [Fact]
    public void A_helper_that_gives_up_is_not_asked_again_at_once()
    {
        var (desk, c) = Held();
        desk.Receive(20, Update(c, "arazi", SupportState.Failed, 20, reason: "NO_WAY"));
        desk.Tick(22);
        desk.Receive(23, Offer(c, "arazi", arrives: 1));
        desk.Receive(23, Offer(c, "mavera", arrives: 900));
        desk.Tick(27);
        Assert.Equal("mavera", c.Helper);
    }

    [Fact]
    public void Nobody_who_can_ends_as_a_failure_at_the_deadline_and_not_as_done()
    {
        var desk = new SupportDesk("ground", Answer, Lease);
        var c = desk.Open(0, Call(deadline: 60));
        for (double t = 0; t < 80; t++) desk.Tick(t);
        Assert.Equal(SupportState.Failed, c.State);
        Assert.Equal("NOBODY_ANSWERED", c.Reason);
    }
}

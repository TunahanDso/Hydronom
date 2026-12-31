using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class DeckRendezvousTests
{
    [Fact]
    public void A_whole_meeting_goes_through_every_step_in_order()
    {
        var p = new DockProcess("c", "boat", "air");
        var told = new List<DockState>();
        p.Changed = s => told.Add(s.State);
        DockState[] way =
        [
            DockState.SupportRequested, DockState.FeasibilityEvaluation, DockState.RendezvousProposed, DockState.RendezvousAccepted, DockState.Approaching, DockState.RelativeLocalization, DockState.DeckTracking,
            DockState.LandingAuthorized, DockState.Descending, DockState.ContactDetected, DockState.Secured, DockState.Charging, DockState.ChargeCompleted, DockState.ReleaseAuthorized, DockState.TakingOff, DockState.MissionResumed
        ];
        for (int i = 0; i < way.Length; i++) { Assert.False(p.Over); Assert.True(p.To(i, way[i])); }
        Assert.True(p.Over);
        Assert.Equal(way, told);
        Assert.Equal(1, p.Attempts);
        Assert.False(p.To(99, DockState.Approaching));
    }

    [Theory]
    [InlineData(DockState.DeckTracking, DockState.Descending)]   // Nobody goes down without the word of the boat.
    [InlineData(DockState.ContactDetected, DockState.Charging)]  // No current outside closed clamps.
    [InlineData(DockState.Descending, DockState.Secured)]        // No clamps without a contact.
    [InlineData(DockState.Charging, DockState.TakingOff)]        // Nobody starts in closed clamps.
    [InlineData(DockState.RendezvousAccepted, DockState.ContactDetected)]
    [InlineData(DockState.Rejected, DockState.Approaching)]
    [InlineData(DockState.EmergencyRecovery, DockState.Approaching)]
    public void Steps_that_would_skip_something_are_refused(DockState from, DockState to) => Assert.False(DockProcess.May(from, to));

    [Fact]
    public void Every_state_but_the_ends_has_a_way_on_and_a_way_to_an_end()
    {
        var all = Enum.GetValues<DockState>();
        foreach (var s in all)
        {
            var seen = new HashSet<DockState> { s };
            for (bool more = true; more;) more = all.Where(t => !seen.Contains(t) && seen.Any(f => DockProcess.May(f, t))).ToArray() is { Length: > 0 } next && next.All(seen.Add);
            Assert.Contains(seen, q => q is DockState.Rejected or DockState.EmergencyRecovery or DockState.MissionResumed);
        }
    }

    [Fact]
    public void An_attempt_that_was_broken_off_may_begin_again_and_is_counted()
    {
        var p = new DockProcess("c", "boat", "air");
        foreach (var s in (DockState[])[DockState.SupportRequested, DockState.FeasibilityEvaluation, DockState.RendezvousProposed, DockState.RendezvousAccepted, DockState.Approaching, DockState.RelativeLocalization, DockState.DeckTracking,
            DockState.LandingAuthorized, DockState.Descending, DockState.PositionLost, DockState.RelativeLocalization, DockState.DeckTracking, DockState.LandingAuthorized, DockState.Descending, DockState.ContactDetected]) Assert.True(p.To(0, s));
        Assert.Equal(2, p.Attempts);
    }

    [Fact]
    public void The_boat_is_chosen_only_when_it_is_the_sooner_way_that_is_possible()
    {
        EnergyOption Base(double s) => new("base", true, "", s, 10, 80);
        EnergyOption Boat(double s, bool can = true) => new("boat", can, can ? "" : "NO_WAY_BACK", s, 5, 80);
        var stop = new EnergyOption("stop", true, "", 20000, 10, 0);
        Assert.Equal("boat", EnergyOption.Best([Base(900), Boat(700), stop])!.Kind);
        Assert.Equal("base", EnergyOption.Best([Base(600), Boat(700), stop])!.Kind);
        Assert.Equal("base", EnergyOption.Best([Base(900), Boat(100, false), stop])!.Kind);
        Assert.Equal("stop", EnergyOption.Best([Base(900) with { Possible = false }, Boat(100, false), stop])!.Kind);
        Assert.Null(EnergyOption.Best([]));
    }

    [Fact]
    public void Looks_at_the_marker_follow_a_deck_that_moves_and_take_the_error_of_the_satellites_out()
    {
        var dice = new Random(4);
        double Noise(double std) => std * Math.Sqrt(-2 * Math.Log(1 - dice.NextDouble())) * Math.Cos(2 * Math.PI * dice.NextDouble());
        Vec3 Deck(double t) => new(100 + 0.8 * t, 50 + 0.4 * t + 0.3 * Math.Sin(0.3 * t), 0.55);
        var track = new DeckTrack();
        // First only the word of the boat, two and a half meters off.
        for (double t = 0; t < 5; t += 1) track.Hear(t, Deck(t) + new Vec3(2, -1.5, 0), new(0.8, 0.45, 0), 20, 0, 2);
        Assert.InRange((track.At(5) - Deck(5) with { Z = track.At(5).Z }).Length, 1, 4);
        for (double t = 5; t < 15; t += 0.1) { track.Look(t, Deck(t) + new Vec3(Noise(0.1), Noise(0.1), Noise(0.1)), 20 + Noise(2), 0.1); track.Hear(t, Deck(t) + new Vec3(2, -1.5, 0), new(0.8, 0.45, 0), 20, 0, 2); }
        var off = track.At(15) - Deck(15);
        Assert.InRange(Math.Sqrt(off.X * off.X + off.Y * off.Y), 0, 0.2);
        Assert.InRange(track.VelocityMps.X, 0.6, 1.0);
        Assert.InRange(track.Looks(15), 15, 21);
        Assert.Equal(0, track.Looks(30));
    }

    [Fact]
    public void A_deck_that_is_not_seen_becomes_less_certain()
    {
        var track = new DeckTrack();
        for (double t = 0; t < 4; t += 0.1) track.Look(t, new(t, 0, 0), 0, 0.1);
        Assert.True(track.StdAt(4.5) < track.StdAt(6) && track.StdAt(6) < track.StdAt(9));
        track.Forget();
        Assert.False(track.Known);
    }
}

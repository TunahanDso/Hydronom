using Hydronom.Core.Domain;
using Hydronom.Core.Fleet.Operation;
using Xunit;

namespace Hydronom.Core.Tests.Fleet;

public sealed class AbsenceEvidenceTests
{
    private static void Look(AbsenceEvidence a, Func<Vec3, bool> view, int looks = 1, bool empty = true)
    {
        for (int k = 0; k < looks; k++)
        {
            for (int f = 0; f < 8; f++) a.Frame(view);
            a.EndLook(empty);
        }
    }

    private static Func<Vec3, bool> Within(double x, double y, double r) => p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y)) < r;

    [Fact]
    public void Looks_over_the_whole_region_exclude_the_object_and_looks_at_the_middle_alone_do_not()
    {
        AbsenceEvidence all = new(Vec3.Zero, 3), middle = new(Vec3.Zero, 3);
        Look(all, _ => true, 7);
        Look(middle, Within(0, 0, 3), 200);
        Assert.InRange(all.LogRatio(3), -7 * Math.Log(2) - 0.01, -4.2);
        // Two dimensions: exp(-r²/2s²) of the mass lies beyond r = s.
        Assert.InRange(middle.LogRatio(3), -0.75, -0.3);
    }

    [Fact]
    public void The_same_looks_say_less_to_a_vehicle_that_knows_its_place_less_well()
    {
        var a = new AbsenceEvidence(Vec3.Zero, 6);
        Look(a, Within(0, 0, 8), 8);
        Assert.True(a.LogRatio(1) < -4.2 && a.LogRatio(3) > a.LogRatio(1) && a.LogRatio(6) > -1, $"{a.LogRatio(1)} {a.LogRatio(3)} {a.LogRatio(6)}");
    }

    [Fact]
    public void Looks_that_returned_something_or_were_too_short_exclude_nothing()
    {
        var a = new AbsenceEvidence(Vec3.Zero, 2);
        Look(a, _ => true, 5, empty: false);
        a.Frame(_ => true);
        a.Frame(_ => true);
        a.EndLook(true);
        Assert.Equal(0, a.LogRatio(2), 2);
    }

    [Fact]
    public void Search_goes_where_nobody_looked_and_ends_when_nothing_is_left()
    {
        var a = new AbsenceEvidence(new(100, 50, 0), 4);
        Look(a, p => p.X < 102, 6);
        var next = a.NextSpot(4)!.Value;
        Assert.True(next.X > 102 && Math.Abs(next.Y - 50) < 6, $"{next}");
        int goes = 0;
        while (a.NextSpot(4) is { } spot && goes++ < 60) Look(a, Within(spot.X, spot.Y, 8));
        Assert.InRange(goes, 3, 40);
        Assert.True(a.LogRatio(4) < -3);
    }

    [Fact]
    public void Mark_that_returns_in_look_after_look_is_kept_however_poor_its_picture_is()
    {
        var store = new ObservationStore("a");
        SharedObservation O(int k, double ratio, int hits) => new($"o{k}", "a", "aerial-camera", "aerial-camera", k * 3, "map", new(14, 146, 0), 1, ratio, "test", 5000) { Hits = hits };
        Assert.Equal("NOTHING_THERE", store.Add(O(1, -0.3, 1), 100).Reason); // One frame: a flash.
        Assert.Equal("ADDED", store.Add(O(2, -0.3, 4), 100).Reason);
        store.Add(O(3, -0.2, 4), 100);
        var t = Assert.Single(store.Tracks);
        Assert.True(t.LogOdds < 0 && t.IsLasting("aerial-camera") && Math.Abs(t.Position.Y - 146) < 0.1);
    }
}

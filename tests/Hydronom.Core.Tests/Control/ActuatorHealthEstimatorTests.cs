using Hydronom.Core.Control.Degraded;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Core.Tests.Control;

/// <summary>The estimator sees noisy speed, turn and its own orders. The faults stand in the simulated hull only.</summary>
public sealed class ActuatorHealthEstimatorTests(ITestOutputHelper output)
{
    private static readonly PlanarHull Hull = new(16.5, 2.25, 6.2, 11.8, 19.5, 38.0, 3.4, 6.2);
    private static readonly LevelThruster[] Pair = [new(-0.58, 0.26, 1, 0, -18, 32), new(-0.58, -0.26, 1, 0, -18, 32)];

    private sealed record Seen(double? NoticedS, ActuatorHealthEstimator Estimate, int FalseAlarms);

    /// <summary>A boat follows changing headings at cruise speed in gusty wind. After 60 s a fault begins.</summary>
    private static Seen Run(int seed, double share, double? stuck, int channel, double seconds = 120, double dragError = 1.0, double? endsS = null, double? blindFromS = null, bool saysSo = true)
    {
        var random = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        var truth = Hull with { SurgeLinear = Hull.SurgeLinear * dragError, SurgeQuadratic = Hull.SurgeQuadratic * dragError, YawLinear = Hull.YawLinear * dragError, YawQuadratic = Hull.YawQuadratic * dragError };
        var estimate = new ActuatorHealthEstimator(Hull, Pair);
        var s = new PlanarState(0, 0, 0, 0, 0, 0);
        double gustX = 0, gustY = 0, waveMoment = 0;
        double? noticed = null;
        int falseAlarms = 0;
        for (int k = 0; k < seconds * 20; k++)
        {
            double t = k * 0.05, course = 0.9 * Math.Sin(t / 9) + (t % 60 > 30 ? 1.5 : 0);
            double error = Math.IEEERemainder(course - s.Yaw, 2 * Math.PI), u = Math.Cos(s.Yaw) * s.Vx + Math.Sin(s.Yaw) * s.Vy;
            double surge = Math.Clamp(12 + 20 * (1.1 - u), -18, 40), moment = Math.Clamp(9 * error - 6 * s.Rate, -8, 8);
            double[] order = [Math.Clamp(surge / 2 - moment / 0.52, -18, 32), Math.Clamp(surge / 2 + moment / 0.52, -18, 32)];
            bool faulty = t >= 60 && (endsS is not { } end || t < end);
            double[] given = [.. order];
            if (faulty) given[channel] = stuck ?? share * order[channel];
            gustX += 0.05 / 4 * (6 - gustX) + 0.35 * Gauss();
            gustY += 0.05 / 4 * (5 - gustY) + 0.35 * Gauss();
            waveMoment += 0.05 / 1.5 * -waveMoment + 0.06 * Gauss();
            s = truth.Step(s, given[0] + given[1], 0, 0.26 * (given[1] - given[0]) + waveMoment, new(gustX, gustY), 0.05);
            // Without satellites the estimate of the vehicle holds a speed of zero, from one step to the next.
            bool blind = blindFromS is { } b && t >= b && t < b + 45;
            var measured = s with { Vx = blind ? 0 : s.Vx + 0.03 * Gauss(), Vy = blind ? 0 : s.Vy + 0.03 * Gauss(), Rate = s.Rate + 0.008 * Gauss() };
            estimate.Observe(measured, order, !blind || (!saysSo && t < blindFromS + 0.1), 0.05);
            if ((t < 60 || (share == 1 && stuck is null)) && !estimate.AllGood) falseAlarms++;
            if (faulty && noticed is null && (estimate.Of(channel).Share < ActuatorHealthEstimator.ReducedShare || estimate.Of(channel).StuckN != 0)) noticed = t - 60;
        }
        return new(noticed, estimate, falseAlarms);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.15)]
    [InlineData(0.85)]
    public void Good_drives_raise_no_alarm_even_when_the_drag_of_the_profile_is_wrong(double dragError)
    {
        for (int seed = 1; seed <= 8; seed++)
        {
            var seen = Run(seed, 1, null, 0, 180, dragError);
            Assert.True(seen.FalseAlarms == 0 && seen.Estimate.AllGood, $"seed {seed}: {seen.FalseAlarms} {seen.Estimate.Of(0)} {seen.Estimate.Of(1)}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // The state says two steps late that nothing measures the speed any more.
    public void Lost_satellites_are_no_lost_thrust(bool saysSo)
    {
        for (int seed = 1; seed <= 8; seed++)
        {
            // Lost at different moments of the piece of time that the estimate works with.
            var seen = Run(seed, 1, null, 0, 180, blindFromS: 70 + seed * 0.15, saysSo: saysSo);
            Assert.True(seen.FalseAlarms == 0 && seen.Estimate.AllGood, $"seed {seed}: {seen.FalseAlarms} {seen.Estimate.Of(0)} {seen.Estimate.Of(1)}");
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.25)]
    [InlineData(0.5)]
    public void A_drive_that_lost_thrust_is_found_on_either_side(double share)
    {
        foreach (int channel in new[] { 0, 1 })
            for (int seed = 1; seed <= 6; seed++)
            {
                var seen = Run(seed, share, null, channel);
                output.WriteLine($"share {share} ch {channel} seed {seed}: noticed {seen.NoticedS:F1} s, {seen.Estimate.Of(channel)}, other {seen.Estimate.Of(1 - channel)}");
                // Half a loss shows only when the drive is used, and the boat can still be steered with it.
                Assert.True(seen.NoticedS < (share < 0.4 ? 12 : 25), $"{seen.NoticedS}");
                Assert.InRange(seen.Estimate.Of(channel).Share, share - 0.2, share + 0.2);
                Assert.True(seen.Estimate.Of(1 - channel).Share > 0.75);
            }
    }

    [Fact]
    public void A_drive_stuck_with_thrust_is_found()
    {
        foreach (int channel in new[] { 0, 1 })
            for (int seed = 1; seed <= 6; seed++)
            {
                var seen = Run(seed, 0, 14, channel);
                var e = seen.Estimate.Of(channel);
                output.WriteLine($"stuck ch {channel} seed {seed}: noticed {seen.NoticedS:F1} s, {e}, other {seen.Estimate.Of(1 - channel)}");
                Assert.True(seen.NoticedS < 12, $"{seen.NoticedS}");
            }
    }

    [Fact]
    public void A_drive_that_works_again_is_trusted_again()
    {
        for (int seed = 1; seed <= 6; seed++)
        {
            var seen = Run(seed, 0.4, null, 0, 200, endsS: 110);
            output.WriteLine($"seed {seed}: {seen.Estimate.Of(0)} {seen.Estimate.Of(1)}");
            Assert.True(seen.Estimate.Of(0).Share > 0.8);
        }
    }

    [Fact]
    public void A_drive_that_reports_its_failure_is_believed_at_once()
    {
        var estimate = new ActuatorHealthEstimator(Hull, Pair);
        estimate.Report(1, false);
        Assert.Equal(0, estimate.Of(1).Share);
        Assert.False(estimate.AllGood);
        estimate.Report(1, true);
        Assert.True(estimate.AllGood);
    }
}

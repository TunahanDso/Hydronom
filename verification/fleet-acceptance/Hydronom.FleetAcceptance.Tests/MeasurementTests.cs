using Hydronom.FleetAcceptance;
using Xunit;

namespace Hydronom.FleetAcceptance.Tests;

public class MeasurementTests
{
    [Fact]
    public void Unmeasured_metric_is_never_written_as_zero()
    {
        var m = Metric.NotMeasured("RenderPerformance", "ms", "no renderer");
        Assert.False(m.IsMeasured);
        Assert.Null(m.Value);
        Assert.Equal("not_measured", m.CsvValue);
        Assert.DoesNotContain("0", m.CsvValue);
    }

    [Fact]
    public void Bounded_stats_do_not_grow_with_sample_count()
    {
        var stats = new BoundedStats(100, buckets: 20, ring: 32);
        for (int i = 0; i < 100_000; i++) stats.Add(i % 100);
        Assert.Equal(100_000, stats.Count);
        Assert.Equal(32, stats.StoredSamples);
        Assert.InRange(stats.Percentile(0.5), 40, 60);
        Assert.Equal(32, stats.Recent().Length);
    }

    [Fact]
    public void Post_mission_stopped_time_is_idle_not_active()
    {
        var clock = new MissionClock();
        var moving = new[] { new VehicleMotion("bh-mavera", true, 1.2, "survey:A") };
        var stopped = new[] { new VehicleMotion("bh-mavera", true, 0.01, null) };
        clock.Observe(10, operationRunning: true, moving);
        clock.Observe(5, operationRunning: false, moving);
        clock.Observe(20, operationRunning: false, stopped);
        Assert.Equal(10, clock.ActiveMissionS);
        Assert.Equal(20, clock.PostMissionS);
        Assert.Equal(25, clock.IdleS);
        Assert.True(clock.VehiclesStoppedAfterEnd);
        Assert.Equal(35, clock.ObservedS);
    }

    [Fact]
    public void Duration_catalog_covers_the_required_horizons()
    {
        Assert.Equal(900, EnduranceCatalog.ParseSeconds("15min"));
        Assert.Equal(1800, EnduranceCatalog.ParseSeconds("30min"));
        Assert.Equal(3600, EnduranceCatalog.ParseSeconds("1h"));
        Assert.Equal(10800, EnduranceCatalog.ParseSeconds("3h"));
        Assert.Equal(28800, EnduranceCatalog.ParseSeconds("8h"));
        Assert.Equal(86400, EnduranceCatalog.ParseSeconds("24h"));
    }

    [Fact]
    public void Memory_trend_uses_heap_samples_not_cumulative_allocation()
    {
        var trend = new MemoryTrend();
        trend.Add(0, 100, 200);
        trend.Add(3600, 102, 204);
        Assert.InRange(trend.HeapSlopeMbPerHour ?? double.NaN, 1.5, 2.5);
        Assert.InRange(trend.RssSlopeMbPerHour ?? double.NaN, 3.5, 4.5);
    }
}

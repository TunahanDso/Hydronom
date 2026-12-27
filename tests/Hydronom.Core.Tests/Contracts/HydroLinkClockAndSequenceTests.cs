using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L05 independent clock mapping, uncertainty budget, clock regression latch,
/// wrapping sequence arithmetic, and reboot epoch-advance tests.
/// </summary>
public sealed class HydroLinkClockAndSequenceTests
{
    [Fact]
    public void IdenticalElapsedDurationFromDifferentStartEpochs_ProducesIdenticalDecisions()
    {
        var mapperA = new HydroLinkClockMapperV2(maxUncertaintyBudgetUs: 20_000, maxDriftPpm: 500);
        var mapperB = new HydroLinkClockMapperV2(maxUncertaintyBudgetUs: 20_000, maxDriftPpm: 500);

        Assert.Equal(ClockMappingStatus.Valid, mapperA.UpdateCalibration(1_000, 50_000, 3_000));
        Assert.Equal(ClockMappingStatus.Valid, mapperB.UpdateCalibration(9_000_001_000, 77_000_050_000, 9_000_003_000));

        // Same elapsed 100 ms on host and 80 ms on peer (20 ms age + 1 ms uncertainty <= 50 ms budget)
        var resA = mapperA.MapPeerEvent(50_000 + 80_000, 2_000 + 100_000, maxAllowedAgeUs: 50_000);
        var resB = mapperB.MapPeerEvent(77_000_050_000 + 80_000, 9_000_002_000 + 100_000, maxAllowedAgeUs: 50_000);

        Assert.True(resA.IsUsable);
        Assert.Equal(resA.IsUsable, resB.IsUsable);
        Assert.Equal(resA.Status, resB.Status);
        Assert.Equal(resA.EffectiveAgeUs, resB.EffectiveAgeUs);
        Assert.Equal(resA.UncertaintyUs, resB.UncertaintyUs);
    }

    [Fact]
    public void ExcessiveUncertaintyAndBackwardClockJump_AreRejectedAndNeverExtendAuthority()
    {
        // High RTT (> 5 ms budget) rejected
        var strict = new HydroLinkClockMapperV2(maxUncertaintyBudgetUs: 5_000, maxDriftPpm: 500);
        Assert.Equal(ClockMappingStatus.UncertaintyExceeded, strict.UpdateCalibration(1_000, 10_000, 25_000));
        Assert.False(strict.MapPeerEvent(10_000, 25_000, 100_000).IsUsable);

        // Long uncalibrated drift exceeds budget -> rejected
        var drifting = new HydroLinkClockMapperV2(maxUncertaintyBudgetUs: 10_000, maxDriftPpm: 1_000);
        Assert.Equal(ClockMappingStatus.Valid, drifting.UpdateCalibration(1_000, 1_000, 3_000));
        // After 20 seconds at 1000 ppm, accumulated drift uncertainty = 20 ms > 10 ms budget -> rejected
        var tooUncertain = drifting.MapPeerEvent(20_001_000, 20_003_000, 500_000);
        Assert.False(tooUncertain.IsUsable);
        Assert.Equal(ClockMappingStatus.UncertaintyExceeded, tooUncertain.Status);

        // Backward host clock jump latches ClockRegressionDetected permanently until explicit ResetLocal()
        var mapper = new HydroLinkClockMapperV2(maxUncertaintyBudgetUs: 20_000, maxDriftPpm: 500);
        Assert.Equal(ClockMappingStatus.Valid, mapper.UpdateCalibration(10_000, 50_000, 12_000));
        var reg = mapper.MapPeerEvent(50_000, hostNowUs: 5_000, maxAllowedAgeUs: 500_000);
        Assert.Equal(ClockMappingStatus.ClockRegressionDetected, reg.Status);
        Assert.False(reg.IsUsable);
        Assert.True(mapper.IsRegressionLatched);
        // Subsequent forward timestamps still rejected while regression is latched
        Assert.False(mapper.MapPeerEvent(60_000, hostNowUs: 20_000, maxAllowedAgeUs: 500_000).IsUsable);
    }

    [Fact]
    public void WrappingSequenceAndPeerReboot_RequireStrictEpochAdvance()
    {
        var guard = new HydroLinkEpochSequenceGuardV2();
        Assert.Equal(SequenceOrderingStatus.Accepted, guard.Observe(1, uint.MaxValue));
        Assert.Equal(SequenceOrderingStatus.Accepted, guard.Observe(1, 0u));
        Assert.Equal(SequenceOrderingStatus.RejectedDuplicate, guard.Observe(1, 0u));
        Assert.Equal(SequenceOrderingStatus.RejectedReorderedOrStale, guard.Observe(1, uint.MaxValue));
        Assert.Equal(SequenceOrderingStatus.RejectedEpochAdvanceRequired, guard.Observe(1, 1u, peerRestartedFlag: true));
        Assert.Equal(SequenceOrderingStatus.RejectedEpochRegressed, guard.Observe(0, 1u));
        Assert.Equal(SequenceOrderingStatus.AcceptedNewEpoch, guard.Observe(2, 0u, peerRestartedFlag: true));
    }
}

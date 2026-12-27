using System;

namespace Hydronom.Contracts;

public enum ClockMappingStatus : byte
{
    Valid = 0,
    Uncalibrated = 1,
    UncertaintyExceeded = 2,
    ClockRegressionDetected = 3,
    DriftBudgetExceeded = 4
}

public enum SequenceOrderingStatus : byte
{
    Accepted = 0,
    AcceptedNewEpoch = 1,
    RejectedDuplicate = 2,
    RejectedReorderedOrStale = 3,
    RejectedEpochRegressed = 4,
    RejectedEpochAdvanceRequired = 5
}

public sealed record ClockMappingResult(
    ClockMappingStatus Status,
    bool IsUsable,
    long MappedHostTimeUs,
    ulong UncertaintyUs,
    ulong EffectiveAgeUs);

/// <summary>
/// HYD-L05 independent-clock mapping with explicit offset, RTT/skew uncertainty budget,
/// drift guard, and fail-closed clock-regression detection.
/// Mirrors <c>hydrust_core::clock_sync::ClockMapper</c>.
///
/// Guarantees:
/// - Streams with identical elapsed durations starting from arbitrary epochs yield identical decisions.
/// - Targets/samples whose timing uncertainty exceeds <see cref="MaxUncertaintyBudgetUs"/> are rejected.
/// - Any backward clock jump immediately latches <see cref="ClockMappingStatus.ClockRegressionDetected"/>
///   so existing leases/authority can NEVER be extended.
/// </summary>
public sealed class HydroLinkClockMapperV2
{
    public ulong MaxUncertaintyBudgetUs { get; }
    public uint MaxDriftPpm { get; }

    private bool _calibrated;
    private long _offsetHostMinusPeerUs;
    private ulong _calibrationUncertaintyUs;
    private ulong _lastCalibrationHostUs;
    private ulong? _lastObservedHostUs;
    private ulong? _lastObservedPeerUs;
    private bool _regressionLatched;

    public HydroLinkClockMapperV2(ulong maxUncertaintyBudgetUs = 25_000, uint maxDriftPpm = 500)
    {
        if (maxUncertaintyBudgetUs == 0)
            throw new ArgumentOutOfRangeException(nameof(maxUncertaintyBudgetUs));
        MaxUncertaintyBudgetUs = maxUncertaintyBudgetUs;
        MaxDriftPpm = maxDriftPpm;
    }

    public bool IsCalibrated => _calibrated;
    public bool IsRegressionLatched => _regressionLatched;
    public long OffsetHostMinusPeerUs => _offsetHostMinusPeerUs;

    /// <summary>
    /// Updates the host-peer clock offset from a round-trip timing exchange:
    /// host_send_us -> peer_rx_us -> host_recv_us.
    /// Half-RTT bounds the instantaneous synchronization uncertainty.
    /// </summary>
    public ClockMappingStatus UpdateCalibration(ulong hostSendUs, ulong peerTimestampUs, ulong hostRecvUs)
    {
        if (_regressionLatched)
            return ClockMappingStatus.ClockRegressionDetected;

        if (hostRecvUs < hostSendUs)
        {
            _regressionLatched = true;
            return ClockMappingStatus.ClockRegressionDetected;
        }

        if ((_lastObservedHostUs.HasValue && hostRecvUs < _lastObservedHostUs.Value) ||
            (_lastObservedPeerUs.HasValue && peerTimestampUs < _lastObservedPeerUs.Value))
        {
            _regressionLatched = true;
            return ClockMappingStatus.ClockRegressionDetected;
        }

        ulong rttUs = hostRecvUs - hostSendUs;
        ulong halfRttUs = (rttUs + 1) / 2;
        ulong hostMidUs = hostSendUs + (rttUs / 2);

        if (halfRttUs > MaxUncertaintyBudgetUs)
            return ClockMappingStatus.UncertaintyExceeded;

        long newOffset = unchecked((long)hostMidUs - (long)peerTimestampUs);

        // If already calibrated, verify observed drift stays within ppm budget
        if (_calibrated && hostMidUs > _lastCalibrationHostUs)
        {
            ulong elapsedUs = hostMidUs - _lastCalibrationHostUs;
            long deltaOffset = Math.Abs(newOffset - _offsetHostMinusPeerUs);
            ulong maxAllowedDeltaUs = ((elapsedUs * MaxDriftPpm) / 1_000_000UL) + halfRttUs + _calibrationUncertaintyUs;
            if ((ulong)deltaOffset > maxAllowedDeltaUs)
                return ClockMappingStatus.DriftBudgetExceeded;
        }

        _offsetHostMinusPeerUs = newOffset;
        _calibrationUncertaintyUs = halfRttUs;
        _lastCalibrationHostUs = hostMidUs;
        _lastObservedHostUs = hostRecvUs;
        _lastObservedPeerUs = peerTimestampUs;
        _calibrated = true;
        return ClockMappingStatus.Valid;
    }

    /// <summary>
    /// Evaluates a peer-timestamped event against current host monotonic time and returns
    /// worst-case age including accumulated drift uncertainty.
    /// </summary>
    public ClockMappingResult MapPeerEvent(ulong peerEventUs, ulong hostNowUs, ulong maxAllowedAgeUs)
    {
        if (_regressionLatched)
            return new(ClockMappingStatus.ClockRegressionDetected, false, 0, ulong.MaxValue, ulong.MaxValue);

        if (_lastObservedHostUs.HasValue && hostNowUs < _lastObservedHostUs.Value)
        {
            _regressionLatched = true;
            return new(ClockMappingStatus.ClockRegressionDetected, false, 0, ulong.MaxValue, ulong.MaxValue);
        }

        if (!_calibrated)
            return new(ClockMappingStatus.Uncalibrated, false, 0, ulong.MaxValue, ulong.MaxValue);

        _lastObservedHostUs = hostNowUs;

        ulong sinceCalUs = hostNowUs >= _lastCalibrationHostUs ? hostNowUs - _lastCalibrationHostUs : 0;
        ulong driftUncertaintyUs = (sinceCalUs * MaxDriftPpm) / 1_000_000UL;
        ulong totalUncertaintyUs = _calibrationUncertaintyUs + driftUncertaintyUs;

        if (totalUncertaintyUs > MaxUncertaintyBudgetUs)
            return new(ClockMappingStatus.UncertaintyExceeded, false, 0, totalUncertaintyUs, ulong.MaxValue);

        long mappedHostUs = unchecked((long)peerEventUs + _offsetHostMinusPeerUs);
        long signedAge = unchecked((long)hostNowUs - mappedHostUs);

        // Conservative worst-case age includes synchronization uncertainty; future beyond uncertainty is invalid.
        if (signedAge < -(long)totalUncertaintyUs)
            return new(ClockMappingStatus.UncertaintyExceeded, false, mappedHostUs, totalUncertaintyUs, ulong.MaxValue);

        ulong conservativeAgeUs = signedAge < 0
            ? totalUncertaintyUs
            : (ulong)signedAge + totalUncertaintyUs;

        bool withinAge = conservativeAgeUs <= maxAllowedAgeUs;
        return new(
            withinAge ? ClockMappingStatus.Valid : ClockMappingStatus.UncertaintyExceeded,
            IsUsable: withinAge,
            MappedHostTimeUs: mappedHostUs,
            UncertaintyUs: totalUncertaintyUs,
            EffectiveAgeUs: conservativeAgeUs);
    }

    public void ResetLocal()
    {
        _calibrated = false;
        _offsetHostMinusPeerUs = 0;
        _calibrationUncertaintyUs = 0;
        _lastCalibrationHostUs = 0;
        _lastObservedHostUs = null;
        _lastObservedPeerUs = null;
        _regressionLatched = false;
    }
}

/// <summary>
/// HYD-L05 epoch and wrapping 32-bit sequence ordering guard.
/// Rejects duplicates, reordered frames, and epoch regressions; handles u32 wrap-around cleanly;
/// requires a strictly higher epoch after peer restart/counter reset.
/// </summary>
public sealed class HydroLinkEpochSequenceGuardV2
{
    private ulong? _currentEpoch;
    private uint? _lastSequence;

    public ulong? CurrentEpoch => _currentEpoch;
    public uint? LastSequence => _lastSequence;

    public SequenceOrderingStatus Observe(ulong sessionEpoch, uint sequence, bool peerRestartedFlag = false)
    {
        if (sessionEpoch == 0)
            return SequenceOrderingStatus.RejectedEpochRegressed;

        if (!_currentEpoch.HasValue)
        {
            _currentEpoch = sessionEpoch;
            _lastSequence = sequence;
            return SequenceOrderingStatus.Accepted;
        }

        if (sessionEpoch < _currentEpoch.Value)
            return SequenceOrderingStatus.RejectedEpochRegressed;

        if (sessionEpoch > _currentEpoch.Value)
        {
            _currentEpoch = sessionEpoch;
            _lastSequence = sequence;
            return SequenceOrderingStatus.AcceptedNewEpoch;
        }

        // Same epoch: if peer indicates reboot/counter reset without advancing epoch, reject fail-closed!
        if (peerRestartedFlag)
            return SequenceOrderingStatus.RejectedEpochAdvanceRequired;

        uint prev = _lastSequence!.Value;
        uint delta = unchecked(sequence - prev);
        if (delta == 0)
            return SequenceOrderingStatus.RejectedDuplicate;
        if (delta >= 0x8000_0000u)
            return SequenceOrderingStatus.RejectedReorderedOrStale;

        _lastSequence = sequence;
        return SequenceOrderingStatus.Accepted;
    }
}
